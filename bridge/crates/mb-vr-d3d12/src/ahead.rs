//! Quadros entre os do jogo: a última imagem dele, levada para onde os olhos estão agora.
//!
//! ```text
//!  cor + profundidade + vetores ─► adiante.hlsl ─► cor + profundidade novas ─► a `Stage` de sempre
//! ```
//!
//! Vem antes da [`crate::stereo::Stage`], então serve a todos os modos. Girar a cabeça continua com o runtime do headset, que
//! já faz isso sem erro; aqui entram o que ele não sabe fazer: andar com a cabeça e o que se mexe no jogo.

use std::mem::ManuallyDrop;
use std::time::{Duration, Instant};

use mb_vr::math::{Pose, Quat, Vec3};
use mb_vr::{Eye, View};
use windows::Win32::Foundation::RECT;
use windows::Win32::Graphics::Direct3D::D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST;
use windows::Win32::Graphics::Direct3D12::*;
use windows::Win32::Graphics::Dxgi::Common::*;
use windows::Win32::Graphics::Dxgi::DXGI_ERROR_WAIT_TIMEOUT;
use windows::core::{Error, Interface, Result};

use crate::aim;
use crate::capture::{Image, Taken, TakenDepth};
use crate::gpu::{self, Clock};
use crate::stereo::{Part, Shot};

static VERTEX: &[u8] = include_bytes!("../shaders/adiante_vs.cso");
static PIXEL: &[u8] = include_bytes!("../shaders/adiante_ps.cso");
static COMPUTE: &[u8] = include_bytes!("../shaders/adiante_cs.cso");

const IN_FLIGHT: usize = 3;
/// Imagem, profundidade e vetores; e, no cálculo, as duas saídas.
const DESCRIPTORS: usize = 5;
const TARGETS: usize = 2;
const WAIT_MS: u32 = 1000;
/// Um olho que andou mais que isto não andou: o jogo ou o headset mudou de lugar.
const TOO_FAR: f32 = 0.3;
/// Até onde continuar um movimento, em intervalos do jogo.
const MOST_AHEAD: f32 = 3.0;
/// Imagens mais espaçadas que isto (22 por segundo) não dizem a velocidade de nada.
const SLOWEST: Duration = Duration::from_millis(45);

/// `Vista`, em `adiante.hlsl`.
#[derive(Debug, Clone, Copy, Default)]
#[repr(C)]
struct Constants {
    window: [f32; 4],
    lens: [f32; 4],
    moved: [f32; 3],
    ahead: f32,
    before: [[f32; 4]; 3],
    world: [f32; 2],
    hands: [f32; 2],
    limit: f32,
    moves: f32,
    scale: [f32; 2],
    depth: [f32; 4],
    motion: [f32; 4],
    output: [f32; 4],
    turn: [[f32; 4]; 3],
}

const CONSTANTS: usize = size_of::<Constants>() / 4;

struct Frame {
    allocator: ID3D12CommandAllocator,
    list: ID3D12GraphicsCommandList,
    done: u64,
    /// O que este quadro lê, vivo até a GPU terminar.
    sources: Vec<ID3D12Resource>,
}

struct Work {
    image: Image,
    color: ID3D12Resource,
    depth: ID3D12Resource,
    pipeline: ID3D12PipelineState,
    /// Feita na fila de cálculo.
    aside: bool,
}

/// A fila de cálculo: roda junto com o desenho do jogo. Na de desenho, meio milissegundo nosso no meio dos raios do jogo custava
/// dois a ele.
struct Aside {
    queue: ID3D12CommandQueue,
    frames: Vec<(ID3D12CommandAllocator, ID3D12GraphicsCommandList)>,
    /// A fila de VR já leu a imagem de antes.
    read: ID3D12Fence,
    clock: Clock,
}

impl Aside {
    fn new(device: &ID3D12Device) -> Result<Self> {
        let kind = D3D12_COMMAND_LIST_TYPE_COMPUTE;
        // SAFETY: device vivo; estruturas completas.
        unsafe {
            let queue = gpu::compute_queue(device)?;
            let frames = (0..IN_FLIGHT)
                .map(|_| gpu::command_list_for(device, kind))
                .collect::<Result<Vec<_>>>()?;
            Ok(Self {
                read: device.CreateFence(0, D3D12_FENCE_FLAG_NONE)?,
                clock: Clock::new(device, &queue, IN_FLIGHT)?,
                queue,
                frames,
            })
        }
    }
}

/// Quem faz os quadros entre os do jogo. O nosso é uma conta com o que o motor já entrega ([`Ahead`]); outro pode vir no lugar.
pub trait Maker {
    /// `taken` com os olhos em `now` (no espaço dela) e o jogo no instante `at`. As texturas novas valem até a próxima chamada, na
    /// fila de VR. `None` = falta a câmera ou a profundidade desta imagem.
    fn step(&mut self, taken: &Taken, now: [Vec3; 2], at: Instant) -> Result<Option<Taken>>;

    /// O tempo médio de GPU desde a última pergunta, em ms.
    fn spent(&mut self) -> Option<f64>;
}

pub struct Ahead {
    device: ID3D12Device,
    queue: ID3D12CommandQueue,
    root: ID3D12RootSignature,
    views: ID3D12DescriptorHeap,
    targets: ID3D12DescriptorHeap,
    frames: Vec<Frame>,
    fence: ID3D12Fence,
    sent: u64,
    work: Option<Work>,
    clock: Clock,
    /// `None` = esta placa não tem.
    aside: Option<Aside>,
}

/// Uma parte da imagem e a câmera dela.
pub(crate) struct Piece {
    pub(crate) part: Part,
    pub(crate) view: View,
    pub(crate) eye: Option<Eye>,
}

pub(crate) fn pieces(shot: Shot) -> Vec<Piece> {
    let one = |part, view, eye| Piece { part, view, eye };
    match shot {
        Shot::Half { eye, view, .. } => vec![one(Part::Whole, view, Some(eye))],
        Shot::One { main, image, .. } => vec![one(Part::Whole, image, Some(main))],
        Shot::Same { views } => vec![one(Part::Whole, views[0], None)],
        Shot::Both { views } => vec![
            one(Part::LeftHalf, views[0], Some(Eye::Left)),
            one(Part::RightHalf, views[1], Some(Eye::Right)),
        ],
    }
}

/// A mesma imagem, com os olhos em `now`.
pub(crate) fn moved(mut shot: Shot, now: [Vec3; 2]) -> Shot {
    match &mut shot {
        Shot::Half { eye, view, .. } => view.pose.position = now[eye.index()],
        Shot::One { main, image, views } => {
            image.pose.position = now[main.index()];
            for (v, at) in views.iter_mut().zip(now) {
                v.pose.position = at;
            }
        }
        Shot::Same { views } | Shot::Both { views } => {
            for (v, at) in views.iter_mut().zip(now) {
                v.pose.position = at;
            }
        }
    }
    shot
}

/// Quanto continuar o que se mexe, e as câmeras de antes.
fn pace(taken: &Taken, pieces: &[Piece], at: Instant) -> Option<(f32, Vec<Pose>)> {
    let (_, then) = taken.before?;
    let step = taken.at.checked_duration_since(then)?;
    if step.is_zero() || step > SLOWEST {
        return None;
    }
    let ahead = at.saturating_duration_since(taken.at).as_secs_f32() / step.as_secs_f32();
    Some((ahead.min(MOST_AHEAD), before(taken, pieces)?))
}

/// As câmeras da imagem anterior, uma por parte desta.
fn before(taken: &Taken, pieces: &[Piece]) -> Option<Vec<Pose>> {
    let old = self::pieces(taken.before?.0);
    let same = old.len() == pieces.len() && old.iter().zip(pieces).all(|(a, b)| a.eye == b.eye);
    same.then(|| old.iter().map(|p| p.view.pose).collect())
}

/// A parte `part` de uma área de textura.
pub(crate) fn inside([left, top, width, height]: [u32; 4], [l, t, r, b]: [f32; 4]) -> [f32; 4] {
    let (w, h) = (width as f32, height as f32);
    let x = (l * w).round();
    let y = (t * h).round();
    [
        left as f32 + x,
        top as f32 + y,
        (r * w).round() - x,
        (b * h).round() - y,
    ]
}

/// O giro e o lugar, em linhas: `(x, y, z, 1)` de uns eixos para os outros.
fn rows(turn: Quat, at: Vec3) -> [[f32; 4]; 3] {
    let [a, b, c] = [Vec3::RIGHT, Vec3::UP, -Vec3::FORWARD].map(|v| turn.rotate(v));
    [
        [a.x, b.x, c.x, at.x],
        [a.y, b.y, c.y, at.y],
        [a.z, b.z, c.z, at.z],
    ]
}

fn constants(
    depth: &TakenDepth,
    piece: &Piece,
    now: Vec3,
    turned: Quat,
    past: Option<(f32, Pose)>,
) -> Option<Constants> {
    let pose = piece.view.pose;
    let moved = pose.rotation.conjugate().rotate(now - pose.position);
    if moved.length() > TOO_FAR || !moved.is_finite() {
        return None;
    }
    let window = piece.part.window();
    let [l, t, r, b] = window;
    let world = depth.inverse_metres();
    let mut c = Constants {
        window: [l, t, r - l, b - t],
        lens: aim::tangents(piece.view.fov, (1, 1)),
        moved: [moved.x, moved.y, moved.z],
        world,
        hands: depth.hands.map_or(world, |h| h.inverse_metres),
        limit: depth.hands.map_or(2.0, |h| h.beyond),
        depth: inside(depth.area, window),
        turn: rows(turned.conjugate() * pose.rotation, Vec3::ZERO),
        ..Default::default()
    };
    if let Some(((ahead, old), motion)) = past.zip(depth.motion.as_ref()) {
        let turn = old.rotation.conjugate();
        c.before = rows(
            turn * pose.rotation,
            turn.rotate(pose.position - old.position),
        );
        c.ahead = ahead;
        c.moves = 1.0;
        c.scale = [motion.scale[0] / (r - l), motion.scale[1] / (b - t)];
        c.motion = inside(motion.area, window);
    }
    Some(c)
}

fn view(format: DXGI_FORMAT) -> D3D12_SHADER_RESOURCE_VIEW_DESC {
    D3D12_SHADER_RESOURCE_VIEW_DESC {
        Format: format,
        ViewDimension: D3D12_SRV_DIMENSION_TEXTURE2D,
        Shader4ComponentMapping: D3D12_DEFAULT_SHADER_4_COMPONENT_MAPPING,
        Anonymous: D3D12_SHADER_RESOURCE_VIEW_DESC_0 {
            Texture2D: D3D12_TEX2D_SRV {
                MipLevels: 1,
                ..Default::default()
            },
        },
    }
}

impl Ahead {
    /// `queue`: a fila de VR.
    pub fn new(device: &ID3D12Device, queue: &ID3D12CommandQueue) -> Result<Self> {
        let frames = (0..IN_FLIGHT)
            .map(|_| {
                gpu::command_list(device).map(|(allocator, list)| Frame {
                    allocator,
                    list,
                    done: 0,
                    sources: Vec::new(),
                })
            })
            .collect::<Result<Vec<_>>>()?;
        let heap = |kind, count: usize, flags| {
            // SAFETY: device vivo; estrutura completa.
            unsafe {
                device.CreateDescriptorHeap(&D3D12_DESCRIPTOR_HEAP_DESC {
                    Type: kind,
                    NumDescriptors: count as u32,
                    Flags: flags,
                    NodeMask: 0,
                })
            }
        };
        Ok(Self {
            // SAFETY: device vivo; o shader é o do crate e contém a assinatura.
            root: unsafe { device.CreateRootSignature(0, VERTEX) }?,
            views: heap(
                D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV,
                DESCRIPTORS * IN_FLIGHT,
                D3D12_DESCRIPTOR_HEAP_FLAG_SHADER_VISIBLE,
            )?,
            targets: heap(
                D3D12_DESCRIPTOR_HEAP_TYPE_RTV,
                TARGETS * IN_FLIGHT,
                D3D12_DESCRIPTOR_HEAP_FLAG_NONE,
            )?,
            frames,
            // SAFETY: device vivo.
            fence: unsafe { device.CreateFence(0, D3D12_FENCE_FLAG_NONE) }?,
            sent: 0,
            work: None,
            clock: Clock::new(device, queue, IN_FLIGHT)?,
            aside: Aside::new(device).ok(),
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
            "a GPU não terminou o quadro intermediário anterior",
        ))
    }

    fn work(&mut self, image: Image) -> Result<()> {
        if self.work.as_ref().is_some_and(|w| w.image == image) {
            return Ok(());
        }
        self.wait(self.sent)?;
        self.work = None;
        let formats = [image.format, DXGI_FORMAT_R32_FLOAT];
        let aside = self.aside.is_some() && formats.iter().all(|f| gpu::writable(&self.device, *f));
        let flags = if aside {
            D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS
        } else {
            D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET
        };
        let target =
            |format| gpu::texture(&self.device, (image.width, image.height), format, flags);
        let code = |c: &'static [u8]| D3D12_SHADER_BYTECODE {
            pShaderBytecode: c.as_ptr().cast(),
            BytecodeLength: c.len(),
        };
        let mut desc = D3D12_GRAPHICS_PIPELINE_STATE_DESC {
            pRootSignature: ManuallyDrop::new(Some(self.root.clone())),
            VS: code(VERTEX),
            PS: code(PIXEL),
            SampleMask: u32::MAX,
            RasterizerState: D3D12_RASTERIZER_DESC {
                FillMode: D3D12_FILL_MODE_SOLID,
                CullMode: D3D12_CULL_MODE_NONE,
                ..Default::default()
            },
            PrimitiveTopologyType: D3D12_PRIMITIVE_TOPOLOGY_TYPE_TRIANGLE,
            NumRenderTargets: TARGETS as u32,
            SampleDesc: DXGI_SAMPLE_DESC {
                Count: 1,
                Quality: 0,
            },
            ..Default::default()
        };
        for (i, format) in formats.into_iter().enumerate() {
            desc.RTVFormats[i] = format;
            desc.BlendState.RenderTarget[i].RenderTargetWriteMask =
                D3D12_COLOR_WRITE_ENABLE_ALL.0 as u8;
        }
        // SAFETY: device vivo; estruturas completas.
        let pipeline = unsafe {
            if aside {
                let mut desc = D3D12_COMPUTE_PIPELINE_STATE_DESC {
                    pRootSignature: ManuallyDrop::new(Some(self.root.clone())),
                    CS: code(COMPUTE),
                    ..Default::default()
                };
                let made = self.device.CreateComputePipelineState(&desc);
                ManuallyDrop::drop(&mut desc.pRootSignature);
                made
            } else {
                self.device.CreateGraphicsPipelineState(&desc)
            }
        };
        // SAFETY: a referência criada acima, solta uma vez.
        unsafe { ManuallyDrop::drop(&mut desc.pRootSignature) };
        self.work = Some(Work {
            image,
            color: target(formats[0])?,
            depth: target(formats[1])?,
            pipeline: pipeline?,
            aside,
        });
        Ok(())
    }

    fn draw(
        &mut self,
        taken: &Taken,
        depth: &TakenDepth,
        pieces: &[(Part, Constants)],
    ) -> Result<(ID3D12Resource, ID3D12Resource)> {
        self.work(taken.image)?;
        let i = self.sent as usize % IN_FLIGHT;
        self.wait(self.frames[i].done)?;
        let Some(work) = &self.work else {
            return Err(Error::empty());
        };
        let aside = self.aside.as_mut().filter(|_| work.aside);
        let Frame {
            allocator, list, ..
        } = &self.frames[i];
        let (allocator, list, clock, side) = match aside {
            Some(a) => {
                let (allocator, list) = &a.frames[i];
                (allocator, list, &mut a.clock, Some((&a.queue, &a.read)))
            }
            None => (allocator, list, &mut self.clock, None),
        };
        if self.frames[i].done > 0 {
            clock.read(i);
        }
        let motion = depth.motion.as_ref();
        let outputs = [&work.color, &work.depth];
        // SAFETY: a GPU terminou com este alocador e estes descritores. O que lemos está em `COMMON`, de onde a leitura pelo
        // shader não precisa de barreira, e volta sozinho no fim.
        unsafe {
            let size = |kind| self.device.GetDescriptorHandleIncrementSize(kind) as usize;
            let step = size(D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
            let base = self.views.GetCPUDescriptorHandleForHeapStart();
            let place = |n: usize| D3D12_CPU_DESCRIPTOR_HANDLE {
                ptr: base.ptr + (i * DESCRIPTORS + n) * step,
            };
            let mut table = self.views.GetGPUDescriptorHandleForHeapStart();
            table.ptr += (i * DESCRIPTORS * step) as u64;
            let step = size(D3D12_DESCRIPTOR_HEAP_TYPE_RTV);
            let base = self.targets.GetCPUDescriptorHandleForHeapStart();
            let targets: [_; TARGETS] = std::array::from_fn(|n| D3D12_CPU_DESCRIPTOR_HANDLE {
                ptr: base.ptr + (i * TARGETS + n) * step,
            });
            let device = &self.device;
            device.CreateShaderResourceView(&taken.texture, None, place(0));
            device.CreateShaderResourceView(&depth.texture, Some(&view(depth.format)), place(1));
            // Sem vetores, a vista é vazia e o shader não a lê.
            let format = motion.map_or(DXGI_FORMAT_R16G16_FLOAT, |m| m.format);
            device.CreateShaderResourceView(
                motion.map(|m| &m.texture),
                Some(&view(format)),
                place(2),
            );
            for (n, (output, target)) in outputs.into_iter().zip(targets).enumerate() {
                if side.is_some() {
                    device.CreateUnorderedAccessView(output, None, None, place(3 + n));
                } else {
                    // A assinatura pede as duas vistas preenchidas, mesmo sem uso no desenho.
                    let empty = D3D12_UNORDERED_ACCESS_VIEW_DESC {
                        Format: DXGI_FORMAT_R8G8B8A8_UNORM,
                        ViewDimension: D3D12_UAV_DIMENSION_TEXTURE2D,
                        ..Default::default()
                    };
                    device.CreateUnorderedAccessView(None, None, Some(&empty), place(3 + n));
                    device.CreateRenderTargetView(output, None, target);
                }
            }

            allocator.Reset()?;
            list.Reset(allocator, &work.pipeline)?;
            clock.start(list, i);
            let rest = D3D12_RESOURCE_STATE_COMMON;
            let paint = if side.is_some() {
                D3D12_RESOURCE_STATE_UNORDERED_ACCESS
            } else {
                D3D12_RESOURCE_STATE_RENDER_TARGET
            };
            for output in outputs {
                gpu::transition(list, output, rest, paint);
            }
            list.SetDescriptorHeaps(&[Some(self.views.clone())]);
            if side.is_some() {
                list.SetComputeRootSignature(&self.root);
                list.SetComputeRootDescriptorTable(0, table);
            } else {
                list.SetGraphicsRootSignature(&self.root);
                list.SetGraphicsRootDescriptorTable(0, table);
                list.OMSetRenderTargets(TARGETS as u32, Some(targets.as_ptr()), false, None);
                list.IASetPrimitiveTopology(D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
            }
            let (w, h) = (work.image.width as f32, work.image.height as f32);
            for (part, constants) in pieces {
                let [l, t, r, b] = part.window();
                if side.is_some() {
                    let whole = [0, 0, work.image.width, work.image.height];
                    let output = inside(whole, part.window());
                    let c = Constants {
                        output,
                        ..*constants
                    };
                    let c = std::ptr::from_ref(&c).cast();
                    list.SetComputeRoot32BitConstants(1, CONSTANTS as u32, c, 0);
                    let groups = |size: f32| (size as u32).div_ceil(8);
                    list.Dispatch(groups(output[2]), groups(output[3]), 1);
                    continue;
                }
                list.SetGraphicsRoot32BitConstants(
                    1,
                    CONSTANTS as u32,
                    std::ptr::from_ref(constants).cast(),
                    0,
                );
                list.RSSetViewports(&[D3D12_VIEWPORT {
                    TopLeftX: l * w,
                    TopLeftY: t * h,
                    Width: (r - l) * w,
                    Height: (b - t) * h,
                    MinDepth: 0.0,
                    MaxDepth: 1.0,
                }]);
                list.RSSetScissorRects(&[RECT {
                    left: (l * w) as i32,
                    top: (t * h) as i32,
                    right: (r * w) as i32,
                    bottom: (b * h) as i32,
                }]);
                list.DrawInstanced(3, 1, 0, 0);
            }
            for output in outputs {
                gpu::transition(list, output, paint, rest);
            }
            clock.end(list, i);
            list.Close()?;
            let lists = [Some(list.cast()?)];
            self.sent += 1;
            match side {
                // A saída é uma só: a fila de VR termina de ler a de antes, e depois espera a nova.
                Some((queue, read)) => {
                    self.queue.Signal(read, self.sent)?;
                    queue.Wait(read, self.sent)?;
                    queue.ExecuteCommandLists(&lists);
                    queue.Signal(&self.fence, self.sent)?;
                    self.queue.Wait(&self.fence, self.sent)?;
                }
                None => {
                    self.queue.ExecuteCommandLists(&lists);
                    self.queue.Signal(&self.fence, self.sent)?;
                }
            }
        }
        let made = (work.color.clone(), work.depth.clone());
        let frame = &mut self.frames[i];
        frame.done = self.sent;
        frame.sources.clear();
        frame
            .sources
            .extend([taken.texture.clone(), depth.texture.clone()]);
        frame.sources.extend(motion.map(|m| m.texture.clone()));
        Ok(made)
    }
}

impl Ahead {
    /// A imagem vista de `to`, com o que se mexe `ahead` intervalos do jogo adiante; negativo = para trás.
    pub(crate) fn seen_from(
        &mut self,
        taken: &Taken,
        to: Shot,
        ahead: f32,
    ) -> Result<Option<Taken>> {
        let Some(shot) = taken.shot else {
            return Ok(None);
        };
        let past = before(taken, &pieces(shot)).map(|poses| (ahead, poses));
        self.go(taken, to, past)
    }

    fn go(
        &mut self,
        taken: &Taken,
        shot: Shot,
        past: Option<(f32, Vec<Pose>)>,
    ) -> Result<Option<Taken>> {
        let (Some(from), Some(depth)) = (taken.shot, &taken.depth) else {
            return Ok(None);
        };
        let (pieces, to) = (pieces(from), self::pieces(shot));
        if pieces.len() != to.len() {
            return Ok(None);
        }
        let all: Option<Vec<_>> = pieces
            .iter()
            .enumerate()
            .map(|(i, piece)| {
                let to = to[i].view.pose;
                let past = past.as_ref().map(|(ahead, poses)| (*ahead, poses[i]));
                constants(depth, piece, to.position, to.rotation, past).map(|c| (piece.part, c))
            })
            .collect();
        let Some(all) = all else { return Ok(None) };
        let (color, inverse) = self.draw(taken, depth, &all)?;
        let image = taken.image;
        let after = to[0].view.pose;
        Ok(Some(
            taken.with(
                color,
                shot,
                TakenDepth {
                    marked: false,
                    texture: inverse,
                    format: DXGI_FORMAT_R32_FLOAT,
                    // Já em 1/metros.
                    near: 1.0,
                    far: None,
                    reversed: true,
                    area: [0, 0, image.width, image.height],
                    hands: None,
                    camera: depth
                        .camera
                        .map(|c| c * pieces[0].view.pose.inverse() * after),
                    motion: None,
                },
            ),
        ))
    }
}

impl Maker for Ahead {
    fn step(&mut self, taken: &Taken, now: [Vec3; 2], at: Instant) -> Result<Option<Taken>> {
        let Some(shot) = taken.shot else {
            return Ok(None);
        };
        let past = pace(taken, &pieces(shot), at);
        self.go(taken, moved(shot, now), past)
    }

    fn spent(&mut self) -> Option<f64> {
        let aside = self.aside.as_mut().and_then(|a| a.clock.mean());
        self.clock.mean().or(aside)
    }
}

impl Drop for Ahead {
    fn drop(&mut self) {
        // As listas e as texturas não podem sumir com a GPU ainda usando.
        if gpu::wait(&self.fence, self.sent, 2 * WAIT_MS) {
            return;
        }
        for f in &self.frames {
            gpu::leak(&f.allocator);
            gpu::leak(&f.list);
            f.sources.iter().for_each(gpu::leak);
        }
        for heap in [&self.views, &self.targets] {
            gpu::leak(heap);
        }
        gpu::leak(&self.root);
        if let Some(w) = &self.work {
            gpu::leak(&w.color);
            gpu::leak(&w.depth);
            gpu::leak(&w.pipeline);
        }
        gpu::leak(&self.fence);
        self.clock.leak();
        if let Some(a) = &self.aside {
            for (allocator, list) in &a.frames {
                gpu::leak(allocator);
                gpu::leak(list);
            }
            gpu::leak(&a.queue);
            gpu::leak(&a.read);
            a.clock.leak();
        }
    }
}

#[cfg(test)]
mod cena;

#[cfg(test)]
pub(crate) mod tests {
    use super::*;
    use crate::capture::TakenMotion;
    use crate::color::Source;
    use crate::gpu_de_teste::{Gpu, transicao};
    use crate::rebuild::tests::textura;
    use mb_vr::math::{Fov, Quat};

    pub(crate) const COR: (u32, u32) = (640, 480);
    const FUNDO: (u32, u32) = (428, 320);
    const PERTO: f32 = 0.02;
    /// Vetores de 16 bits com sinal: 1 = um quarto da imagem.
    const VETOR: f32 = 0.25;

    fn lente() -> Fov {
        Fov {
            left: -0.8,
            right: 0.7,
            up: 0.6,
            down: -0.65,
        }
    }

    /// O mundo no instante `t`: parede a 4 m, chão, um poste parado a 0,8 m e uma caixa que anda a 1,5 m/s, a 1,5 m.
    fn caixa(t: f32) -> f32 {
        -0.5 + 1.5 * t
    }

    /// Cor, distância à câmera e onde o ponto estava em `antes`.
    fn raio(olho: Pose, t: f32, antes: f32, tx: f32, ty: f32) -> ([f32; 3], f32, Vec3) {
        let onda = |v: f32, vezes: f32| 0.5 + 0.35 * (v * vezes).sin();
        let d = olho.rotation.rotate(Vec3::new(tx, ty, -1.0));
        let no_plano = |z: f32| {
            let s = (z - olho.position.z) / d.z;
            (s > 0.0).then(|| (s, olho.position + d * s))
        };
        if let Some((s, p)) = no_plano(-0.8)
            && (p.x - 0.25).abs() < 0.03
        {
            return ([0.9, onda(p.y, 30.0), 0.1], s, p);
        }
        if let Some((s, p)) = no_plano(-1.5)
            && (p.x - caixa(t)).abs() < 0.25
            && p.y.abs() < 0.3
        {
            let era = Vec3::new(p.x - caixa(t) + caixa(antes), p.y, p.z);
            return ([0.8, onda(p.x - caixa(t), 40.0), onda(p.y, 40.0)], s, era);
        }
        let chao = (-1.0 - olho.position.y) / d.y;
        if d.y < 0.0 && olho.position.z + d.z * chao > -4.0 {
            let p = olho.position + d * chao;
            return ([onda(p.x, 8.0), 0.4, onda(p.z, 8.0)], chao, p);
        }
        let (s, p) = no_plano(-4.0).unwrap();
        ([onda(p.x, 7.0), onda(p.y, 7.0), 0.3], s, p)
    }

    fn cada<T>((w, h): (u32, u32), f: impl Fn(f32, f32) -> T) -> Vec<T> {
        let [l, u, dx, dy] = aim::tangents(lente(), (w, h));
        (0..w * h)
            .map(|i| {
                let (x, y) = ((i % w) as f32 + 0.5, (i / w) as f32 + 0.5);
                f(l + x * dx, u + y * dy)
            })
            .collect()
    }

    pub(crate) fn foto(olho: Pose, t: f32) -> Vec<u8> {
        let [_, _, dx, dy] = aim::tangents(lente(), COR);
        cada(COR, |x, y| {
            let mut soma = [0.0; 3];
            for (a, b) in [(-0.25, -0.25), (0.25, -0.25), (-0.25, 0.25), (0.25, 0.25)] {
                let (c, ..) = raio(olho, t, t, x + a * dx, y + b * dy);
                soma.iter_mut().zip(c).for_each(|(s, c)| *s += c / 4.0);
            }
            [soma[0], soma[1], soma[2], 1.0].map(|c| (c * 255.0).round() as u8)
        })
        .concat()
    }

    /// A cabeça vai e volta de lado, 8 cm a 1,5 Hz, balançando o olhar junto.
    pub(crate) fn olho(t: f32) -> Pose {
        let fase = (t * 1.5 * std::f32::consts::TAU).sin();
        let lado = Vec3::new(0.08 * fase, 0.1, 0.02 * fase);
        Pose::new(lado, Quat::from_yaw(0.25 * fase))
    }

    pub(crate) fn captura(
        gpu: &mut Gpu,
        t: f32,
        antes: f32,
        inicio: Instant,
        vetores: bool,
    ) -> Taken {
        let (agora, velho) = (olho(t), olho(antes));
        let cor = textura(gpu, COR, DXGI_FORMAT_R8G8B8A8_UNORM, &foto(agora, t));
        let fundo = cada(FUNDO, |x, y| {
            (PERTO / raio(agora, t, antes, x, y).1).to_le_bytes()
        })
        .concat();
        let [l, u, dx, dy] = aim::tangents(lente(), (1, 1));
        let mexe = cada(FUNDO, |x, y| {
            let (_, _, era) = raio(agora, t, antes, x, y);
            let [a, b] = aim::seen_from(velho, era).unwrap();
            let de = [(x - l) / dx, (y - u) / dy];
            let para = [(a - l) / dx, (b - u) / dy];
            let n = |i: usize| ((para[i] - de[i]) / VETOR * 32767.0).round() as i16;
            [n(0).to_le_bytes(), n(1).to_le_bytes()].concat()
        })
        .concat();
        let depth = textura(gpu, FUNDO, DXGI_FORMAT_R32_FLOAT, &fundo);
        let motion = textura(gpu, FUNDO, DXGI_FORMAT_R16G16_SNORM, &mexe);
        let mut taken = Taken::de_teste(
            &gpu.device,
            cor,
            Image {
                width: COR.0,
                height: COR.1,
                format: DXGI_FORMAT_R8G8B8A8_UNORM,
            },
            Source {
                format: DXGI_FORMAT_R8G8B8A8_UNORM,
                declared: None,
                hdr_output: false,
            },
        );
        let shot = |pose| {
            let view = View { pose, fov: lente() };
            Shot::Half {
                pair: 0,
                eye: Eye::Left,
                view,
            }
        };
        let quando = |t: f32| inicio + Duration::from_secs_f32(t);
        taken.shot = Some(shot(agora));
        taken.at = quando(t);
        taken.before = Some((shot(velho), quando(antes)));
        let area = [0, 0, FUNDO.0, FUNDO.1];
        taken.depth = Some(TakenDepth {
            marked: false,
            texture: depth,
            format: DXGI_FORMAT_R32_FLOAT,
            near: PERTO,
            far: None,
            reversed: true,
            area,
            hands: None,
            camera: None,
            motion: vetores.then_some(TakenMotion {
                texture: motion,
                format: DXGI_FORMAT_R16G16_SNORM,
                area,
                scale: [VETOR; 2],
            }),
        });
        taken
    }

    pub(crate) fn ler(gpu: &mut Gpu, r: &ID3D12Resource) -> Vec<u8> {
        let (a, b) = (
            D3D12_RESOURCE_STATE_COPY_DEST,
            D3D12_RESOURCE_STATE_RENDER_TARGET,
        );
        // SAFETY: textura viva.
        let desc = unsafe { r.GetDesc() };
        let size = (desc.Width as u32, desc.Height);
        let copy = gpu::target(&gpu.device, size, desc.Format).unwrap();
        // SAFETY: as duas em `COMMON`, de onde a cópia não precisa de barreira, e vivas até o fim do envio.
        gpu.enviar(|l| unsafe { l.CopyResource(&copy, r) }).unwrap();
        gpu.enviar(|l| transicao(l, &copy, a, b)).unwrap();
        gpu.ler(&copy, false).unwrap()
    }

    /// Quanto por cento dos pontos erra mais que 24 de 255.
    pub(crate) fn erra(a: &[u8], certa: &[u8]) -> f32 {
        let ruins = a
            .chunks(4)
            .zip(certa.chunks(4))
            .filter(|(a, b)| (0..3).any(|c| a[c].abs_diff(b[c]) > 24))
            .count();
        400.0 * ruins as f32 / certa.len() as f32
    }

    pub(crate) fn gravar(nome: &str, rgba: &[u8]) {
        gravar_de(COR, nome, rgba);
    }

    pub(crate) fn gravar_de((w, h): (u32, u32), nome: &str, rgba: &[u8]) {
        if let Some(pasta) = std::env::var_os("MB_VR_PNG") {
            let pasta = std::path::PathBuf::from(pasta);
            std::fs::create_dir_all(&pasta).unwrap();
            mb_vr::png::write_rgb(&pasta.join(nome), w, h, rgba).unwrap();
        }
    }

    /// Uma linha de `fita.csv` (ver `tape`): largura, altura, formato e os números do texto.
    #[cfg(debug_assertions)]
    fn linha(fita: &str, tipo: &str, n: &str) -> (u32, u32, DXGI_FORMAT, Vec<f32>) {
        let c: Vec<&str> = (fita.lines())
            .map(|l| l.splitn(9, ';').collect::<Vec<_>>())
            .find(|c| c[0] == tipo && c[1] == n)
            .unwrap();
        let numero = |c: char| c.is_ascii_digit() || "+-.e".contains(c);
        let texto = c[8].split(|c| !numero(c)).filter_map(|t| t.parse().ok());
        let inteiro = |i: usize| c[i].parse::<u32>().unwrap();
        let formato = DXGI_FORMAT(inteiro(7) as i32);
        (inteiro(5), inteiro(6), formato, texto.collect())
    }

    /// A câmera do jogo nos nossos eixos, e a lente.
    #[cfg(debug_assertions)]
    fn camera(n: &[f32]) -> View {
        let nosso = |v: &[f32]| Vec3::new(v[0], v[2], -v[1]);
        let (f, u) = (nosso(&n[4..7]), nosso(&n[7..10]));
        let volta = Quat::from_yaw((-f.x).atan2(-f.z));
        let lado = volta.rotate(Vec3::RIGHT);
        let sobe = Quat::from_axis_angle(lado, f.y.asin());
        let antes = (sobe * volta).rotate(Vec3::UP);
        let rola = antes.cross(u).dot(f).atan2(antes.dot(u));
        let rotation = (Quat::from_axis_angle(f, rola) * sobe * volta).normalized();
        let m = &n[13..29];
        View {
            pose: Pose::new(nosso(&n[10..13]), rotation),
            fov: Fov {
                left: ((-1.0 - m[8]) / m[0]).atan(),
                right: ((1.0 - m[8]) / m[0]).atan(),
                up: ((1.0 - m[9]) / m[5]).atan(),
                down: ((-1.0 - m[9]) / m[5]).atan(),
            },
        }
    }

    /// Os nossos quadros a partir de uma gravação do jogo: `MB_VR_FITA` é a pasta, e cada linha de `pares.txt` diz a imagem, o
    /// fundo dela, o fundo da anterior, quanto adiante (1 = um quadro) e o arquivo de saída. Girar fica para quem compara.
    /// Em `full`, `MB_VR_LENTE` é a lente do olho esquerdo.
    #[cfg(debug_assertions)]
    #[test]
    #[ignore = "precisa de uma gravação do jogo"]
    fn de_uma_gravacao() {
        let pasta = std::path::PathBuf::from(std::env::var_os("MB_VR_FITA").unwrap());
        let fita = std::fs::read_to_string(pasta.join("fita.csv")).unwrap();
        let _vez = crate::um_por_vez();
        let mut gpu = Gpu::nova(None, false).unwrap();
        let mut ahead = Ahead::new(&gpu.device, &gpu.queue).unwrap();
        // Com um olho em cada metade, a câmera gravada é a que cobre os dois: aqui vem a lente do esquerdo, em graus.
        let lente = std::env::var("MB_VR_LENTE").ok().map(|l| {
            let g: Vec<f32> = l.split(';').map(|n| n.parse().unwrap()).collect();
            let [left, right, up, down] = [g[0], g[1], g[2], g[3]].map(f32::to_radians);
            Fov {
                left,
                right,
                up,
                down,
            }
        });
        let ler_arquivo = |tipo: &str, n: &str| {
            let n: u32 = n.parse().unwrap();
            std::fs::read(pasta.join(format!("{tipo}-{n:02}.bin"))).unwrap()
        };
        for par in std::fs::read_to_string(pasta.join("pares.txt"))
            .unwrap()
            .lines()
        {
            let p: Vec<&str> = par.split_whitespace().collect();
            let [imagem, fundo, anterior, adiante, saida] = p[..] else {
                panic!("{par}")
            };
            let (w, h, formato, _) = linha(&fita, "mostrada", imagem);
            let (dw, dh, _, n) = linha(&fita, "fundo", fundo);
            let (vw, vh, vformato, v) = linha(&fita, "vetores", fundo);
            let (.., antes) = linha(&fita, "fundo", anterior);
            let cor = textura(&mut gpu, (w, h), formato, &ler_arquivo("mostrada", imagem));
            // O estêncil vem em outra camada: aqui só há a profundidade.
            let depth = textura(
                &mut gpu,
                (dw, dh),
                DXGI_FORMAT_R32_FLOAT,
                &ler_arquivo("fundo", fundo),
            );
            // Só os dois primeiros canais dizem o movimento.
            let vetores = ler_arquivo("vetores", fundo);
            let (vetores, vformato) = match vformato {
                DXGI_FORMAT_R16G16B16A16_FLOAT => {
                    let dois = vetores.chunks(8).flat_map(|p| &p[..4]).copied();
                    (dois.collect(), DXGI_FORMAT_R16G16_FLOAT)
                }
                outro => (vetores, outro),
            };
            let motion = textura(&mut gpu, (vw, vh), vformato, &vetores);
            let image = Image {
                width: w,
                height: h,
                format: formato,
            };
            let color = Source {
                format: formato,
                declared: None,
                hdr_output: false,
            };
            let mut taken = Taken::de_teste(&gpu.device, cor, image, color);
            let (agora, mut velha) = (camera(&n), camera(&antes));
            // Andar é do jogo, e por isso continuado; virar é da cabeça, e por isso sabido.
            velha.pose.position = agora.pose.position;
            let shot = |view: View| match lente {
                Some(fov) => {
                    let outra = Fov {
                        left: -fov.right,
                        right: -fov.left,
                        ..fov
                    };
                    Shot::Both {
                        views: [fov, outra].map(|fov| View { fov, ..view }),
                    }
                }
                None => Shot::Half {
                    pair: 0,
                    eye: Eye::Left,
                    view,
                },
            };
            let passo = Duration::from_millis(16);
            let inicio = Instant::now();
            taken.shot = Some(shot(agora));
            taken.at = inicio + passo;
            taken.before = Some((shot(velha), inicio));
            let (a, b) = (n[13 + 10], n[13 + 14]);
            let area = |n: &[f32]| [n[1], n[0], n[2], n[3]].map(|v| v as u32);
            taken.depth = Some(TakenDepth {
                marked: false,
                texture: depth,
                format: DXGI_FORMAT_R32_FLOAT,
                near: b / (1.0 - a),
                far: (a < 0.0).then(|| -b / a),
                reversed: true,
                area: area(&n),
                hands: (n.len() >= 36).then(|| {
                    let [escala, soma, perto] = n[33..36] else {
                        unreachable!()
                    };
                    let conta = 1.0 / (escala * perto);
                    crate::stereo::Hands {
                        beyond: soma,
                        inverse_metres: [conta, -soma * conta],
                    }
                }),
                camera: None,
                motion: Some(TakenMotion {
                    texture: motion,
                    format: vformato,
                    area: area(&v),
                    scale: [n[29], n[30]],
                }),
            });
            let quando = inicio + passo + passo.mul_f32(adiante.parse().unwrap());
            let nova = ahead
                .step(&taken, [agora.pose.position; 2], quando)
                .unwrap()
                .unwrap();
            std::fs::write(pasta.join(saida), ler(&mut gpu, &nova.texture)).unwrap();
        }
        println!(
            "{:.3} ms de GPU por quadro",
            ahead.spent().unwrap_or_default()
        );
    }

    /// No tamanho de um headset, com os dois olhos na mesma imagem. O tempo de verdade é o do relógio de parede: é o que o jogo perde.
    #[test]
    #[ignore = "mede a placa"]
    fn cost_at_headset_size() {
        const COLOR: (u32, u32) = (4128, 2208);
        const DEPTH: (u32, u32) = (2394, 1281);
        let _vez = crate::um_por_vez();
        let mut gpu = Gpu::nova(None, false).unwrap();
        let mut ahead = Ahead::new(&gpu.device, &gpu.queue).unwrap();
        let start = Instant::now();
        let mut taken = captura(&mut gpu, 0.15, 0.137, start, true);
        // A mesma cena, esticada: o que custa é o tamanho e as bordas.
        let grow = |from: &[u8], (w, h): (u32, u32), (tw, th): (u32, u32)| -> Vec<u8> {
            let at = |x: u32, y: u32| {
                let (x, y) = ((x * 2 % tw) * w / tw, y * h / th);
                let i = ((y * w + x) * 4) as usize;
                <[u8; 4]>::try_from(&from[i..i + 4]).unwrap()
            };
            (0..th)
                .flat_map(|y| (0..tw).flat_map(move |x| at(x, y)))
                .collect()
        };
        let (now, old) = (olho(0.15), olho(0.137));
        let color = grow(&foto(now, 0.15), COR, COLOR);
        let near = cada(FUNDO, |x, y| {
            (PERTO / raio(now, 0.15, 0.137, x, y).1).to_le_bytes()
        });
        let depth = grow(&near.concat(), FUNDO, DEPTH);
        taken.texture = textura(&mut gpu, COLOR, DXGI_FORMAT_R8G8B8A8_UNORM, &color);
        (taken.image.width, taken.image.height) = COLOR;
        let area = [0, 0, DEPTH.0, DEPTH.1];
        let d = taken.depth.as_mut().unwrap();
        d.texture = textura(&mut gpu, DEPTH, DXGI_FORMAT_R32_FLOAT, &depth);
        d.area = area;
        let motion = vec![40u8; (DEPTH.0 * DEPTH.1 * 4) as usize];
        let m = d.motion.as_mut().unwrap();
        m.texture = textura(&mut gpu, DEPTH, DXGI_FORMAT_R16G16_SNORM, &motion);
        m.area = area;
        m.scale = [0.02; 2];
        let both = |pose| Shot::Both {
            views: [View { pose, fov: lente() }; 2],
        };
        taken.shot = Some(both(now));
        taken.before = taken.before.map(|(_, at)| (both(old), at));
        for (name, aside) in [("cabeça parada", 0.0), ("cabeça andando", 0.004)] {
            let eyes = [now.position + Vec3::RIGHT * aside; 2];
            let mut run = |times: u32| {
                let began = Instant::now();
                for _ in 0..times {
                    let at = taken.at + Duration::from_millis(12);
                    assert!(ahead.step(&taken, eyes, at).unwrap().is_some());
                }
                ahead.wait(ahead.sent).unwrap();
                began.elapsed().as_secs_f64() * 1e3 / f64::from(times)
            };
            run(100);
            let wall = run(1500);
            println!(
                "{name}: {wall:.2} ms por quadro; pelo relógio da placa, {:.2}",
                ahead.spent().unwrap()
            );
        }
    }

    #[test]
    fn a_cabeca_inverte_e_a_imagem_acompanha() {
        for aside in [true, false] {
            a_cabeca_inverte(aside);
        }
    }

    /// `aside`: na fila de cálculo, ou na de desenho.
    fn a_cabeca_inverte(aside: bool) {
        let depurar = std::env::var_os("MB_VR_DEPURAR").is_some();
        let _vez = crate::um_por_vez();
        let mut gpu = Gpu::nova(None, depurar).unwrap();
        let mut ahead = Ahead::new(&gpu.device, &gpu.queue).unwrap();
        assert!(ahead.aside.is_some());
        if !aside {
            ahead.aside = None;
        }
        let inicio = Instant::now();
        let (jogo, headset) = (1.0 / 72.0, 1.0 / 120.0);
        let mut pior = 0f32;
        let (mut soma, mut soma_sem, mut soma_parada) = (0.0, 0.0, 0.0);
        let quadros = 14;
        // A inversão é em 1/6 s.
        for q in 13..13 + quadros {
            let t = q as f32 * headset;
            // Cada imagem chega ao headset assim que o jogo a mostra.
            let n = (t / jogo).floor();
            let (feita, antes) = (n * jogo, (n - 1.0) * jogo);
            let certa_do_olhar = Pose::new(olho(t).position, olho(feita).rotation);
            let certa = foto(certa_do_olhar, t);
            let mut fazer = |vetores| {
                let taken = captura(&mut gpu, feita, antes, inicio, vetores);
                let quando = inicio + Duration::from_secs_f32(t);
                let nova = ahead
                    .step(&taken, [olho(t).position; 2], quando)
                    .unwrap()
                    .unwrap();
                let Some(Shot::Half { view, .. }) = nova.shot else {
                    panic!();
                };
                assert_eq!(view.pose, certa_do_olhar);
                ler(&mut gpu, &nova.texture)
            };
            let (com, sem) = (fazer(true), fazer(false));
            let parada = foto(olho(feita), feita);
            let e = [&com, &sem, &parada].map(|i| erra(i, &certa));
            println!(
                "{:5.1} ms, imagem de {:4.1} ms atrás: {:.2}%; sem vetores {:.2}%; imagem parada {:.2}%",
                t * 1e3,
                (t - feita) * 1e3,
                e[0],
                e[1],
                e[2]
            );
            if q % 8 == 0 {
                gravar(&format!("adiante-{q}-feita.png"), &com);
                gravar(&format!("adiante-{q}-certa.png"), &certa);
                gravar(&format!("adiante-{q}-parada.png"), &parada);
            }
            pior = pior.max(e[0]);
            soma += e[0];
            soma_sem += e[1];
            soma_parada += e[2];
        }
        let n = quadros as f32;
        println!(
            "média {:.2}%, pior {pior:.2}%; sem vetores {:.2}%; parada {:.2}%; {:.2} ms de GPU",
            soma / n,
            soma_sem / n,
            soma_parada / n,
            ahead.spent().unwrap()
        );
        assert!(pior < 4.0 && soma * 5.0 < soma_parada && soma < soma_sem);
        assert_eq!(ahead.work.as_ref().unwrap().aside, aside);
        gpu.esperar().unwrap();
        let avisos = gpu.avisos();
        assert!(avisos.is_empty(), "{avisos:#?}");
    }
}
