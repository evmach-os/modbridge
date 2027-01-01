//! O modo `depth`: o jogo desenha o olho principal, e o outro sai dessa imagem e da profundidade dela.
//!
//! ```text
//!  profundidade ─► mapa do outro olho (compute) ─┐
//!  imagem do jogo ───────────────────────────────┴─► imagem do outro olho (o que estava escondido continua o fundo)
//! ```
//!
//! Tudo na fila de VR, com as texturas da captura. O tempo de GPU é medido a cada quadro e vai para o log.

use std::mem::{ManuallyDrop, transmute_copy};
use std::time::{Duration, Instant};

use mb_vr::math::{Fov, Pose, Vec3};
use mb_vr::{Eye, View};
use windows::Win32::Foundation::RECT;
use windows::Win32::Graphics::Direct3D::D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST;
use windows::Win32::Graphics::Direct3D12::*;
use windows::Win32::Graphics::Dxgi::Common::*;
use windows::Win32::Graphics::Dxgi::DXGI_ERROR_WAIT_TIMEOUT;
use windows::core::{Error, Interface, Result};

use crate::aim;
use crate::capture::{Image, Picture, Taken, TakenDepth};
use crate::gpu::{self, Clock, ONE_SAMPLE, resource};
use crate::stereo::{Eyes, Part, SameImage, Seen, Shot, Stage};

static CLEAR: &[u8] = include_bytes!("../shaders/olho_limpar.cso");
static SPREAD: &[u8] = include_bytes!("../shaders/olho_espalhar.cso");
static GATHER: &[u8] = include_bytes!("../shaders/olho_juntar.cso");
static FILL: &[u8] = include_bytes!("../shaders/olho_encher.cso");
static BEHIND: &[u8] = include_bytes!("../shaders/olho_fundo.cso");
static VERTEX: &[u8] = include_bytes!("../shaders/olho_vs.cso");
static PIXEL: &[u8] = include_bytes!("../shaders/olho_ps.cso");

/// Quadros que podem estar na GPU ao mesmo tempo.
const IN_FLIGHT: usize = 3;
/// Imagem, profundidade, o fundo guardado (cor e distância), os dois mapas e o fundo borrado.
const DESCRIPTORS: usize = 7;
/// Uma tabela para fazer o fundo novo com o antigo, e outra para usar o novo.
const TABLES: usize = 2;
/// O outro olho, e o fundo.
const TARGETS: usize = 3;
/// `NIVEIS`, em `olho.hlsl`.
const MOST_LEVELS: u32 = 14;
/// Mais perto que isto, em metros, pode ser a mão de quem joga: não entra no fundo.
const ARM: f32 = 0.9;
/// Um olho que andou mais que isto entre duas imagens mudou de lugar.
const TOO_FAR: f32 = 3.0;
/// O outro olho vê para fora coisas que o principal só vê com uma lente mais aberta. Cobrimos até esta distância à frente, em
/// metros: o antebraço ao lado do rosto e o teto de um carro.
const NEAREST: f32 = 0.10;
/// Nenhuma lente passa disto para um lado.
const WIDEST: f32 = 1.4;

/// Na troca de modo as primeiras imagens ainda mudam de brilho e de lugar: nada delas é lembrado.
const SETTLES: Duration = if cfg!(test) {
    Duration::ZERO
} else {
    Duration::from_millis(500)
};

/// `Vista`, em `olho.hlsl`.
#[derive(Debug, Clone, Copy, Default)]
#[repr(C)]
struct Constants {
    area: [u32; 4],
    world: [f32; 2],
    step: f32,
    limit: f32,
    hands: [f32; 2],
    arm: f32,
    level: u32,
    plate: [u32; 2],
    remembers: f32,
    elapsed: f32,
    lens: [f32; 4],
    before: [[f32; 4]; 3],
    marked: u32,
}

const CONSTANTS: usize = size_of::<Constants>() / 4;
const LEVEL: u32 = (std::mem::offset_of!(Constants, level) / 4) as u32;
const WAIT_MS: u32 = 1000;

struct Frame {
    allocator: ID3D12CommandAllocator,
    list: ID3D12GraphicsCommandList,
    done: u64,
    /// O que este quadro lê, vivo até a GPU terminar.
    sources: Option<[ID3D12Resource; 2]>,
}

/// As texturas de trabalho, do tamanho da imagem e da profundidade.
struct Work {
    image: Image,
    area: (u32, u32),
    maps: [ID3D12Resource; 2],
    out: ID3D12Resource,
    pipeline: ID3D12PipelineState,
}

/// O fundo que este olho já viu, sem a mão. Um se faz com o outro.
struct Plate {
    image: Image,
    size: (u32, u32),
    kept: [[ID3D12Resource; 2]; 2],
    blurred: ID3D12Resource,
    levels: u32,
    cells: u32,
    pipeline: ID3D12PipelineState,
    /// O último feito, a câmera dele e quando.
    last: Option<(usize, View, Instant)>,
    /// Quando chegou a primeira imagem.
    since: Instant,
}

pub struct Rebuild {
    device: ID3D12Device,
    queue: ID3D12CommandQueue,
    root: ID3D12RootSignature,
    clear: ID3D12PipelineState,
    spread: ID3D12PipelineState,
    gather: ID3D12PipelineState,
    fill: ID3D12PipelineState,
    views: ID3D12DescriptorHeap,
    target: ID3D12DescriptorHeap,
    frames: Vec<Frame>,
    fence: ID3D12Fence,
    sent: u64,
    work: Option<Work>,
    plate: Option<Plate>,
    clock: Clock,
    without_depth: u32,
}

fn code(c: &'static [u8]) -> D3D12_SHADER_BYTECODE {
    D3D12_SHADER_BYTECODE {
        pShaderBytecode: c.as_ptr().cast(),
        BytecodeLength: c.len(),
    }
}

impl Rebuild {
    pub fn new(device: &ID3D12Device, queue: &ID3D12CommandQueue) -> Result<Self> {
        let frames = (0..IN_FLIGHT)
            .map(|_| {
                gpu::command_list(device).map(|(allocator, list)| Frame {
                    allocator,
                    list,
                    done: 0,
                    sources: None,
                })
            })
            .collect::<Result<Vec<_>>>()?;
        // SAFETY: device e fila vivos; estruturas completas; os shaders são os do crate e contêm a assinatura.
        unsafe {
            let root: ID3D12RootSignature = device.CreateRootSignature(0, VERTEX)?;
            let compute = |shader| {
                let mut desc = D3D12_COMPUTE_PIPELINE_STATE_DESC {
                    pRootSignature: ManuallyDrop::new(Some(root.clone())),
                    CS: code(shader),
                    ..Default::default()
                };
                let pipeline = device.CreateComputePipelineState(&desc);
                ManuallyDrop::drop(&mut desc.pRootSignature);
                pipeline
            };
            let heap = |kind, count: usize, flags| {
                device.CreateDescriptorHeap(&D3D12_DESCRIPTOR_HEAP_DESC {
                    Type: kind,
                    NumDescriptors: count as u32,
                    Flags: flags,
                    NodeMask: 0,
                })
            };
            Ok(Self {
                clear: compute(CLEAR)?,
                spread: compute(SPREAD)?,
                gather: compute(GATHER)?,
                fill: compute(FILL)?,
                root,
                views: heap(
                    D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV,
                    DESCRIPTORS * TABLES * IN_FLIGHT,
                    D3D12_DESCRIPTOR_HEAP_FLAG_SHADER_VISIBLE,
                )?,
                target: heap(
                    D3D12_DESCRIPTOR_HEAP_TYPE_RTV,
                    TARGETS * IN_FLIGHT,
                    D3D12_DESCRIPTOR_HEAP_FLAG_NONE,
                )?,
                frames,
                fence: device.CreateFence(0, D3D12_FENCE_FLAG_NONE)?,
                sent: 0,
                work: None,
                plate: None,
                clock: Clock::new(device, queue, IN_FLIGHT)?,
                without_depth: 0,
                device: device.clone(),
                queue: queue.clone(),
            })
        }
    }

    /// Prepara as texturas. As antigas só saem depois que a GPU terminar com elas.
    fn work(&mut self, image: Image, area: (u32, u32)) -> Result<()> {
        if self
            .work
            .as_ref()
            .is_some_and(|w| w.image == image && w.area == area)
        {
            return Ok(());
        }
        self.wait(self.sent)?;
        self.work = None;
        let map = || self.texture(area, DXGI_FORMAT_R32_UINT, Use::Map);
        self.work = Some(Work {
            image,
            area,
            maps: [map()?, map()?],
            out: self.texture((image.width, image.height), image.format, Use::Target)?,
            pipeline: self.pipeline(PIXEL, &[image.format])?,
        });
        Ok(())
    }

    /// O fundo guardado, com dois terços do tamanho da imagem: chega para o que fica atrás da mão.
    fn plate(&mut self, image: Image) -> Result<()> {
        if self.plate.as_ref().is_some_and(|p| p.image == image) {
            return Ok(());
        }
        self.wait(self.sent)?;
        self.plate = None;
        let size = ((image.width * 2 / 3).max(2), (image.height * 2 / 3).max(2));
        let formats = [image.format, DXGI_FORMAT_R16G16_FLOAT];
        let one = || -> Result<[ID3D12Resource; 2]> {
            Ok([
                self.texture(size, formats[0], Use::Target)?,
                self.texture(size, formats[1], Use::Target)?,
            ])
        };
        let (levels, cells) = levels(size);
        // A cor, quanto dela é guardada, e o brilho.
        let cells = 3 * cells;
        let desc = D3D12_RESOURCE_DESC {
            Dimension: D3D12_RESOURCE_DIMENSION_BUFFER,
            Width: u64::from(cells) * 16,
            Height: 1,
            DepthOrArraySize: 1,
            MipLevels: 1,
            SampleDesc: ONE_SAMPLE,
            Layout: D3D12_TEXTURE_LAYOUT_ROW_MAJOR,
            Flags: D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS,
            ..Default::default()
        };
        self.plate = Some(Plate {
            image,
            size,
            kept: [one()?, one()?],
            blurred: resource(
                &self.device,
                D3D12_HEAP_TYPE_DEFAULT,
                &desc,
                D3D12_RESOURCE_STATE_COMMON,
            )?,
            levels,
            cells,
            pipeline: self.pipeline(BEHIND, &formats)?,
            last: None,
            since: Instant::now(),
        });
        Ok(())
    }

    fn texture(
        &self,
        (width, height): (u32, u32),
        format: DXGI_FORMAT,
        used: Use,
    ) -> Result<ID3D12Resource> {
        let (flags, state) = match used {
            Use::Map => (
                D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS,
                D3D12_RESOURCE_STATE_UNORDERED_ACCESS,
            ),
            Use::Target => (
                D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET,
                D3D12_RESOURCE_STATE_COMMON,
            ),
        };
        let desc = D3D12_RESOURCE_DESC {
            Dimension: D3D12_RESOURCE_DIMENSION_TEXTURE2D,
            Width: u64::from(width),
            Height: height,
            DepthOrArraySize: 1,
            MipLevels: 1,
            Format: format,
            SampleDesc: ONE_SAMPLE,
            Flags: flags,
            ..Default::default()
        };
        resource(&self.device, D3D12_HEAP_TYPE_DEFAULT, &desc, state)
    }

    /// Uma passada na tela inteira.
    fn pipeline(
        &self,
        pixel: &'static [u8],
        formats: &[DXGI_FORMAT],
    ) -> Result<ID3D12PipelineState> {
        let mut desc = D3D12_GRAPHICS_PIPELINE_STATE_DESC {
            pRootSignature: ManuallyDrop::new(Some(self.root.clone())),
            VS: code(VERTEX),
            PS: code(pixel),
            SampleMask: u32::MAX,
            RasterizerState: D3D12_RASTERIZER_DESC {
                FillMode: D3D12_FILL_MODE_SOLID,
                CullMode: D3D12_CULL_MODE_NONE,
                ..Default::default()
            },
            PrimitiveTopologyType: D3D12_PRIMITIVE_TOPOLOGY_TYPE_TRIANGLE,
            NumRenderTargets: formats.len() as u32,
            SampleDesc: ONE_SAMPLE,
            ..Default::default()
        };
        for (i, format) in formats.iter().enumerate() {
            desc.RTVFormats[i] = *format;
            desc.BlendState.RenderTarget[i].RenderTargetWriteMask =
                D3D12_COLOR_WRITE_ENABLE_ALL.0 as u8;
        }
        // SAFETY: device vivo; estrutura completa.
        let pipeline = unsafe { self.device.CreateGraphicsPipelineState(&desc) };
        // SAFETY: a referência criada acima, solta uma vez.
        unsafe { ManuallyDrop::drop(&mut desc.pRootSignature) };
        pipeline
    }

    fn wait(&self, value: u64) -> Result<()> {
        if gpu::wait(&self.fence, value, WAIT_MS) {
            return Ok(());
        }
        Err(Error::new(
            DXGI_ERROR_WAIT_TIMEOUT,
            "a GPU não terminou de reconstruir o olho anterior",
        ))
    }

    /// Desenha o outro olho. `step`: quanto anda na imagem, em larguras dela, um ponto a 1 m. `eye`: a câmera dele no mundo do
    /// jogo, com a lente da imagem.
    fn draw(
        &mut self,
        taken: &Taken,
        depth: &TakenDepth,
        step: f32,
        eye: View,
    ) -> Result<ID3D12Resource> {
        let [_, _, width, height] = depth.area;
        self.work(taken.image, (width, height))?;
        self.plate(taken.image)?;
        let i = self.sent as usize % IN_FLIGHT;
        self.wait(self.frames[i].done)?;
        if self.frames[i].done > 0 {
            self.clock.read(i);
        }
        let (Some(work), Some(plate)) = (&self.work, &mut self.plate) else {
            return Err(Error::empty());
        };
        let world = depth.inverse_metres();
        #[cfg(debug_assertions)]
        let step_wide = step;
        let now = Instant::now();
        let lens = aim::tangents(eye.fov, (1, 1));
        let past = plate
            .last
            .filter(|(_, old, _)| {
                old.fov == eye.fov && old.pose.position.distance(eye.pose.position) < TOO_FAR
            })
            .filter(|_| now.duration_since(plate.since) > SETTLES)
            .map(|(_, old, at)| (before(eye.pose, old.pose), now.duration_since(at)));
        let constants = Constants {
            area: depth.area,
            world,
            step: step * width as f32,
            limit: depth.hands.map_or(2.0, |h| h.beyond),
            hands: depth.hands.map_or(world, |h| h.inverse_metres),
            arm: 1.0 / ARM,
            level: 0,
            plate: plate.size.into(),
            remembers: f32::from(past.is_some()),
            lens,
            before: past.map(|(axes, _)| axes).unwrap_or_default(),
            elapsed: past.map_or(0.0, |(_, time)| time.as_secs_f32()),
            marked: u32::from(depth.marked),
        };
        let old = plate.last.map_or(1, |(n, ..)| n);
        let new = 1 - old;
        let Frame {
            allocator, list, ..
        } = &self.frames[i];
        // SAFETY: a GPU terminou com este alocador e estes descritores. A imagem e a profundidade estão em `COMMON`, de
        // onde a leitura pelo shader não precisa de barreira, e voltam sozinhas no fim.
        unsafe {
            let size = |kind| self.device.GetDescriptorHandleIncrementSize(kind) as usize;
            let step = size(D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
            let base = self.views.GetCPUDescriptorHandleForHeapStart();
            let first = self.views.GetGPUDescriptorHandleForHeapStart();
            let mut tables = [first; TABLES];
            for (t, behind) in [old, new].into_iter().enumerate() {
                let at = (i * TABLES + t) * DESCRIPTORS;
                tables[t].ptr += (at * step) as u64;
                let view = |n: usize| D3D12_CPU_DESCRIPTOR_HANDLE {
                    ptr: base.ptr + (at + n) * step,
                };
                self.device
                    .CreateShaderResourceView(&taken.texture, None, view(0));
                self.device.CreateShaderResourceView(
                    &depth.texture,
                    Some(&D3D12_SHADER_RESOURCE_VIEW_DESC {
                        Format: depth.format,
                        ViewDimension: D3D12_SRV_DIMENSION_TEXTURE2D,
                        Shader4ComponentMapping: D3D12_DEFAULT_SHADER_4_COMPONENT_MAPPING,
                        Anonymous: D3D12_SHADER_RESOURCE_VIEW_DESC_0 {
                            Texture2D: D3D12_TEX2D_SRV {
                                MipLevels: 1,
                                ..Default::default()
                            },
                        },
                    }),
                    view(1),
                );
                for (n, texture) in plate.kept[behind].iter().enumerate() {
                    self.device
                        .CreateShaderResourceView(texture, None, view(2 + n));
                }
                for (n, map) in work.maps.iter().enumerate() {
                    self.device
                        .CreateUnorderedAccessView(map, None, None, view(4 + n));
                }
                self.device.CreateUnorderedAccessView(
                    &plate.blurred,
                    None,
                    Some(&D3D12_UNORDERED_ACCESS_VIEW_DESC {
                        Format: DXGI_FORMAT_UNKNOWN,
                        ViewDimension: D3D12_UAV_DIMENSION_BUFFER,
                        Anonymous: D3D12_UNORDERED_ACCESS_VIEW_DESC_0 {
                            Buffer: D3D12_BUFFER_UAV {
                                NumElements: plate.cells,
                                StructureByteStride: 16,
                                ..Default::default()
                            },
                        },
                    }),
                    view(6),
                );
            }
            let rtv = size(D3D12_DESCRIPTOR_HEAP_TYPE_RTV);
            let heap = self.target.GetCPUDescriptorHandleForHeapStart();
            let [kept_color, kept_depth] = &plate.kept[new];
            let targets = [&work.out, kept_color, kept_depth];
            let targets: [_; TARGETS] = std::array::from_fn(|n| {
                let at = D3D12_CPU_DESCRIPTOR_HANDLE {
                    ptr: heap.ptr + (i * TARGETS + n) * rtv,
                };
                self.device.CreateRenderTargetView(targets[n], None, at);
                at
            });

            allocator.Reset()?;
            list.Reset(allocator, &self.clear)?;
            self.clock.start(list, i);
            #[cfg(debug_assertions)]
            if crate::tape::is_armed() {
                let text = told(depth, step_wide, eye);
                let state = D3D12_RESOURCE_STATE_COMMON.0 as u32;
                for (what, from) in [("cor", &taken.texture), ("profundidade", &depth.texture)] {
                    let (list, from) = (list.as_raw(), from.as_raw());
                    crate::tape::input(what, list, from, state, self.sent as usize, text.clone());
                }
            }
            list.SetDescriptorHeaps(&[Some(self.views.clone())]);
            let values = std::ptr::from_ref(&constants).cast();
            list.SetComputeRootSignature(&self.root);
            list.SetComputeRootDescriptorTable(0, tables[0]);
            list.SetComputeRoot32BitConstants(1, CONSTANTS as u32, values, 0);
            list.SetGraphicsRootSignature(&self.root);
            list.SetGraphicsRootDescriptorTable(0, tables[0]);
            list.SetGraphicsRoot32BitConstants(1, CONSTANTS as u32, values, 0);
            let run = |(width, height): (u32, u32)| {
                list.Dispatch(width.div_ceil(8), height.div_ceil(8), 1);
            };
            run((width, height));
            work.maps.iter().for_each(|m| written(list, m));
            list.SetPipelineState(&self.spread);
            run((width, height));
            work.maps.iter().for_each(|m| written(list, m));

            let (rest, paint) = (
                D3D12_RESOURCE_STATE_COMMON,
                D3D12_RESOURCE_STATE_RENDER_TARGET,
            );
            let full_screen = |(w, h): (u32, u32), to: &[D3D12_CPU_DESCRIPTOR_HANDLE]| {
                list.RSSetViewports(&[D3D12_VIEWPORT {
                    Width: w as f32,
                    Height: h as f32,
                    MaxDepth: 1.0,
                    ..Default::default()
                }]);
                list.RSSetScissorRects(&[RECT {
                    left: 0,
                    top: 0,
                    right: w as i32,
                    bottom: h as i32,
                }]);
                list.OMSetRenderTargets(to.len() as u32, Some(to.as_ptr()), false, None);
                list.IASetPrimitiveTopology(D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
                list.DrawInstanced(3, 1, 0, 0);
            };
            for t in &plate.kept[new] {
                gpu::transition(list, t, rest, paint);
            }
            list.SetPipelineState(&plate.pipeline);
            full_screen(plate.size, &targets[1..]);
            for t in &plate.kept[new] {
                gpu::transition(list, t, paint, rest);
            }

            list.SetComputeRootDescriptorTable(0, tables[1]);
            list.SetGraphicsRootDescriptorTable(0, tables[1]);
            let down = (0..plate.levels).map(|n| (&self.gather, n));
            let up = (0..plate.levels - 1).rev().map(|n| (&self.fill, n));
            for (pipeline, level) in down.chain(up) {
                list.SetPipelineState(pipeline);
                list.SetComputeRoot32BitConstant(1, level, LEVEL);
                run(level_size(plate.size, level));
                written(list, &plate.blurred);
            }

            gpu::transition(list, &work.out, rest, paint);
            list.SetPipelineState(&work.pipeline);
            full_screen((work.image.width, work.image.height), &targets[..1]);
            gpu::transition(list, &work.out, paint, rest);
            self.clock.end(list, i);
            list.Close()?;
            self.queue.ExecuteCommandLists(&[Some(list.cast()?)]);
            self.sent += 1;
            self.queue.Signal(&self.fence, self.sent)?;
        }
        plate.last = Some((new, eye, now));
        let out = work.out.clone();
        self.frames[i].done = self.sent;
        self.frames[i].sources = Some([taken.texture.clone(), depth.texture.clone()]);
        Ok(out)
    }
}

/// Para que serve uma textura de trabalho.
#[derive(Clone, Copy)]
enum Use {
    Map,
    Target,
}

/// O que a fita guarda com cada imagem, para refazer o outro olho fora do jogo: o passo, a profundidade, a câmera e a lente.
#[cfg(debug_assertions)]
fn told(depth: &TakenDepth, step: f32, eye: View) -> String {
    let (p, q, f) = (eye.pose.position, eye.pose.rotation, eye.fov);
    let all = [
        step,
        depth.near,
        depth.far.unwrap_or(0.0),
        f32::from(depth.reversed),
        p.x,
        p.y,
        p.z,
        q.x,
        q.y,
        q.z,
        q.w,
        f.left,
        f.right,
        f.up,
        f.down,
        f32::from(depth.marked),
    ];
    all.map(|v| v.to_string()).join(" ")
}

/// O tamanho de um nível do fundo borrado. O zero já é metade do guardado.
fn level_size((width, height): (u32, u32), level: u32) -> (u32, u32) {
    let side = |s: u32| s.div_ceil(2 << level).max(1);
    (side(width), side(height))
}

/// Quantos níveis até sobrar um ponto só, e quantos pontos somam.
fn levels(size: (u32, u32)) -> (u32, u32) {
    let (mut count, mut cells) = (0, 0);
    loop {
        let (w, h) = level_size(size, count);
        count += 1;
        cells += w * h;
        if w * h == 1 || count == MOST_LEVELS {
            return (count, cells);
        }
    }
}

/// Dos eixos de `now` para os de `old`, em linhas.
fn before(now: Pose, old: Pose) -> [[f32; 4]; 3] {
    let turn = old.rotation.conjugate();
    let [x, y, z] =
        [Vec3::RIGHT, Vec3::UP, -Vec3::FORWARD].map(|a| turn.rotate(now.rotation.rotate(a)));
    let at = turn.rotate(now.position - old.position);
    [
        [x.x, y.x, z.x, at.x],
        [x.y, y.y, z.y, at.y],
        [x.z, y.z, z.z, at.z],
    ]
}

impl Drop for Rebuild {
    fn drop(&mut self) {
        // As listas e as texturas não podem sumir com a GPU ainda usando.
        if gpu::wait(&self.fence, self.sent, 2 * WAIT_MS) {
            return;
        }
        for f in &self.frames {
            gpu::leak(&f.allocator);
            gpu::leak(&f.list);
            f.sources.iter().flatten().for_each(gpu::leak);
        }
        if let Some(w) = &self.work {
            w.maps.iter().for_each(gpu::leak);
            gpu::leak(&w.out);
            gpu::leak(&w.pipeline);
        }
        if let Some(p) = &self.plate {
            p.kept.iter().flatten().for_each(gpu::leak);
            gpu::leak(&p.blurred);
            gpu::leak(&p.pipeline);
        }
        for pipeline in [&self.clear, &self.spread, &self.gather, &self.fill] {
            gpu::leak(pipeline);
        }
        for heap in [&self.views, &self.target] {
            gpu::leak(heap);
        }
        gpu::leak(&self.root);
        gpu::leak(&self.fence);
        self.clock.leak();
    }
}

impl Stage for Rebuild {
    fn eyes(&mut self, picture: &Picture, gaze: Option<[Pose; 2]>) -> Result<Eyes> {
        let taken = &picture.left;
        let Some(Shot::One { main, image, views }) = taken.shot else {
            return SameImage.eyes(picture, gaze);
        };
        let Some(depth) = &taken.depth else {
            self.without_depth += 1;
            return SameImage.eyes(picture, gaze);
        };
        let other = 1 - main.index();
        let turn = image.pose.rotation;
        // Só o que o outro olho está para o lado: é o que a reconstrução imita, e é onde a imagem dele é mostrada.
        let apart = turn
            .conjugate()
            .rotate(views[other].pose.position - image.pose.position)
            .x;
        let at = Pose::new(
            image.pose.position + turn.rotate(Vec3::new(apart, 0.0, 0.0)),
            turn,
        );
        let wide = image.fov.right.tan() - image.fov.left.tan();
        // O jogo também anda sem a cabeça. Sem a câmera dele, vale só ela.
        let place = depth.camera.map_or(at, |c| c * image.pose.inverse() * at);
        let eye = View {
            pose: place,
            fov: image.fov,
        };
        let rebuilt = self.draw(taken, depth, apart / wide, eye)?;
        let mut eyes = [taken.texture.clone(), taken.texture.clone()];
        eyes[other] = rebuilt;
        let [left, right] = eyes;
        let cut = views.map(|v| cut(image.fov, v.fov));
        let mut seen = cut.map(|(fov, _)| Seen {
            pose: image.pose,
            fov: Some(fov),
        });
        seen[other].pose = at;
        Ok(Eyes {
            left,
            right: Some(right),
            seen: Some(seen),
            part: cut.map(|(_, part)| part),
        })
    }

    fn report(&mut self) -> Option<String> {
        let without = std::mem::take(&mut self.without_depth);
        let mut text = Vec::new();
        if let Some(mean) = self.clock.mean() {
            text.push(format!("outro olho em {mean:.2} ms de GPU"));
        }
        if without > 0 {
            text.push(format!(
                "{without} imagens sem profundidade (no jogo, ligue o DLSS ou o DLAA)"
            ));
        }
        (!text.is_empty()).then(|| text.join(", "))
    }
}

/// A lente do olho principal: cobre a vista dos dois olhos, com `margin` radianos por lado para a imagem que chega atrasada, e
/// se abre só para o lado do outro olho, até caber o que está perto. Muda de lado com o olho principal.
pub fn lens_for(views: [View; 2], main: Eye, margin: f32) -> Fov {
    let [a, b] = views.map(|v| v.fov);
    let mut lens = Fov {
        left: (a.left.min(b.left) - margin).max(-WIDEST),
        right: (a.right.max(b.right) + margin).min(WIDEST),
        up: (a.up.max(b.up) + margin).min(WIDEST),
        down: (a.down.min(b.down) - margin).max(-WIDEST),
    };
    let more = views[0].pose.position.distance(views[1].pose.position) / NEAREST;
    match main {
        Eye::Right => lens.left = lens.left.min((a.left.tan() - more).atan()).max(-WIDEST),
        Eye::Left => lens.right = lens.right.max((b.right.tan() + more).atan()).min(WIDEST),
    }
    lens
}

/// O pedaço da imagem que um olho enxerga, e o campo de visão dele.
fn cut(image: Fov, eye: Fov) -> (Fov, Part) {
    let fov = Fov {
        left: eye.left.max(image.left),
        right: eye.right.min(image.right),
        up: eye.up.min(image.up),
        down: eye.down.max(image.down),
    };
    if fov.left >= fov.right || fov.down >= fov.up {
        return (image, Part::Whole);
    }
    let (l, r) = (image.left.tan(), image.right.tan());
    let (u, d) = (image.up.tan(), image.down.tan());
    let x = |angle: f32| (angle.tan() - l) / (r - l);
    let y = |angle: f32| (u - angle.tan()) / (u - d);
    let part = Part::Window([x(fov.left), y(fov.up), x(fov.right), y(fov.down)]);
    (fov, part)
}

/// O próximo passo só começa depois que este terminar de escrever.
///
/// # Safety
/// `list` está gravando, e `resource` vive até a GPU terminar com ela.
unsafe fn written(list: &ID3D12GraphicsCommandList, resource: &ID3D12Resource) {
    // SAFETY: mesma representação; o `ManuallyDrop` não solta a referência, que continua sendo de quem chamou.
    unsafe {
        list.ResourceBarrier(&[D3D12_RESOURCE_BARRIER {
            Type: D3D12_RESOURCE_BARRIER_TYPE_UAV,
            Flags: D3D12_RESOURCE_BARRIER_FLAG_NONE,
            Anonymous: D3D12_RESOURCE_BARRIER_0 {
                UAV: ManuallyDrop::new(D3D12_RESOURCE_UAV_BARRIER {
                    pResource: transmute_copy::<
                        ID3D12Resource,
                        ManuallyDrop<Option<ID3D12Resource>>,
                    >(resource),
                }),
            },
        }]);
    }
}

#[cfg(test)]
pub(crate) mod tests {
    use super::*;
    use crate::color::Source;
    use crate::gpu_de_teste::{Gpu, transicao};
    use crate::stereo::Hands;
    use std::collections::HashMap;
    use std::sync::Mutex;
    use std::sync::atomic::AtomicU64;
    use std::sync::atomic::Ordering::SeqCst;
    use windows::Win32::Graphics::Direct3D::ID3DDestructionNotifier;

    const COR: (u32, u32) = (1280, 720);
    const FUNDO: (u32, u32) = (856, 480);
    const PERTO: f32 = 0.02;

    fn lente() -> Fov {
        let lado = 54f32.to_radians();
        Fov {
            left: -lado,
            right: lado,
            up: 44f32.to_radians(),
            down: -55f32.to_radians(),
        }
    }

    /// Uma parede com desenho a 4 m, o chão, o céu, uma caixa a 1 m e um poste fino a 0,7 m. Devolve cor e distância.
    fn raio(olho: f32, tx: f32, ty: f32) -> ([f32; 3], Option<f32>) {
        let onda = |v: f32, vezes: f32| 0.5 + 0.35 * (v * vezes).sin();
        let ponto = |z: f32| (olho + tx * z, ty * z);
        let (x, y) = ponto(0.7);
        if (x - 0.45).abs() < 0.01 && y < 0.4 {
            return ([0.9, 0.9, 0.1], Some(0.7));
        }
        let (x, y) = ponto(1.0);
        if x.abs() < 0.3 && (-0.5..0.3).contains(&y) {
            return ([0.8, onda(x, 40.0), onda(y, 40.0)], Some(1.0));
        }
        if ty < 0.0 && -1.2 / ty < 4.0 {
            let z = -1.2 / ty;
            let (x, _) = ponto(z);
            return ([onda(x, 6.0), 0.4, onda(z, 6.0)], Some(z));
        }
        let (x, y) = ponto(4.0);
        if y < 1.5 {
            return ([onda(x, 5.0), onda(y, 5.0), 0.3], Some(4.0));
        }
        ([0.3, 0.5, 0.5 + 0.3 * ty.min(1.0)], None)
    }

    fn cada<T>((w, h): (u32, u32), f: impl Fn(f32, f32) -> T) -> Vec<T> {
        let l = lente();
        let entre = |a: f32, b: f32, t: f32| a.tan() + (b.tan() - a.tan()) * t;
        (0..w * h)
            .map(|i| {
                let (x, y) = ((i % w) as f32 + 0.5, (i / w) as f32 + 0.5);
                f(
                    entre(l.left, l.right, x / w as f32),
                    entre(l.up, l.down, y / h as f32),
                )
            })
            .collect()
    }

    /// 4 raios por ponto, como a borda suave do jogo.
    fn foto(olho: f32) -> Vec<u8> {
        let l = lente();
        let passo = (l.right.tan() - l.left.tan()) / COR.0 as f32 / 4.0;
        cada(COR, |x, y| {
            let mut soma = [0.0; 3];
            for (dx, dy) in [(-1.0, -1.0), (1.0, -1.0), (-1.0, 1.0), (1.0, 1.0)] {
                let (c, _) = raio(olho, x + dx * passo, y + dy * passo);
                soma.iter_mut().zip(c).for_each(|(s, c)| *s += c / 4.0);
            }
            [soma[0], soma[1], soma[2], 1.0].map(|c| (c * 255.0).round() as u8)
        })
        .concat()
    }

    pub(crate) fn textura(
        gpu: &mut Gpu,
        size: (u32, u32),
        formato: DXGI_FORMAT,
        dados: &[u8],
    ) -> ID3D12Resource {
        let passo = (size.0 * 4).next_multiple_of(256);
        let buffer = resource(
            &gpu.device,
            D3D12_HEAP_TYPE_UPLOAD,
            &D3D12_RESOURCE_DESC {
                Dimension: D3D12_RESOURCE_DIMENSION_BUFFER,
                Width: u64::from(passo * size.1),
                Height: 1,
                DepthOrArraySize: 1,
                MipLevels: 1,
                SampleDesc: ONE_SAMPLE,
                Layout: D3D12_TEXTURE_LAYOUT_ROW_MAJOR,
                ..Default::default()
            },
            D3D12_RESOURCE_STATE_GENERIC_READ,
        )
        .unwrap();
        let destino = gpu
            .textura(
                size,
                formato,
                D3D12_RESOURCE_FLAG_NONE,
                D3D12_RESOURCE_STATE_COMMON,
                None,
            )
            .unwrap();
        // SAFETY: o buffer tem `passo * altura` bytes; os dois vivem até `esperar`.
        unsafe {
            let mut para = std::ptr::null_mut();
            buffer.Map(0, None, Some(&mut para)).unwrap();
            for (y, linha) in dados.chunks(size.0 as usize * 4).enumerate() {
                let para = para.cast::<u8>().add(y * passo as usize);
                para.copy_from_nonoverlapping(linha.as_ptr(), linha.len());
            }
            buffer.Unmap(0, None);
            let de = D3D12_TEXTURE_COPY_LOCATION {
                pResource: transmute_copy(&buffer),
                Type: D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT,
                Anonymous: D3D12_TEXTURE_COPY_LOCATION_0 {
                    PlacedFootprint: D3D12_PLACED_SUBRESOURCE_FOOTPRINT {
                        Offset: 0,
                        Footprint: D3D12_SUBRESOURCE_FOOTPRINT {
                            Format: formato,
                            Width: size.0,
                            Height: size.1,
                            Depth: 1,
                            RowPitch: passo,
                        },
                    },
                },
            };
            gpu.enviar(|l| {
                l.CopyTextureRegion(&gpu::first_subresource(&destino), 0, 0, 0, &de, None);
                // A cópia deixa o destino como destino: só o que foi lido volta sozinho para `COMMON`.
                let (copia, nada) = (D3D12_RESOURCE_STATE_COPY_DEST, D3D12_RESOURCE_STATE_COMMON);
                transicao(l, &destino, copia, nada);
            })
            .unwrap();
        }
        gpu.esperar().unwrap();
        destino
    }

    fn olho(x: f32) -> View {
        View {
            pose: Pose::new(Vec3::new(x, 1.0, 0.0), Default::default()),
            fov: mb_vr::fake::quest3_fov(x < 0.0),
        }
    }

    struct Mesa {
        gpu: Gpu,
        stage: Rebuild,
        // Por último: solta a vez depois da placa.
        _vez: std::sync::MutexGuard<'static, ()>,
    }

    impl Mesa {
        fn nova() -> Self {
            let _vez = crate::um_por_vez();
            let depurar = std::env::var_os("MB_VR_DEPURAR").is_some();
            let gpu = Gpu::nova(None, depurar).unwrap();
            let stage = Rebuild::new(&gpu.device, &gpu.queue).unwrap();
            Self { gpu, stage, _vez }
        }

        fn captura(&mut self, main: Eye, fundo: bool) -> Picture {
            self.captura_de(main, fundo, COR)
        }

        fn captura_de(&mut self, main: Eye, fundo: bool, size: (u32, u32)) -> Picture {
            let views = [olho(-0.032), olho(0.032)];
            let x = views[main.index()].pose.position.x;
            let cor = textura(&mut self.gpu, COR, DXGI_FORMAT_R8G8B8A8_UNORM, &foto(x));
            // A caixa vira "a mão de quem joga", com outra conta: 1/z = 2p - 0,8.
            let p = cada(FUNDO, |tx, ty| {
                raio(x, tx, ty)
                    .1
                    .map_or(0.0, |z| if z == 1.0 { 0.9 } else { PERTO / z })
            });
            let bytes: Vec<u8> = p.iter().flat_map(|p| p.to_le_bytes()).collect();
            let depth = textura(&mut self.gpu, FUNDO, DXGI_FORMAT_R32_FLOAT, &bytes);
            let image = View {
                pose: views[main.index()].pose,
                fov: lente(),
            };
            let mut taken = Taken::de_teste(
                &self.gpu.device,
                cor,
                Image {
                    width: size.0,
                    height: size.1,
                    format: DXGI_FORMAT_R8G8B8A8_UNORM,
                },
                Source {
                    format: DXGI_FORMAT_R8G8B8A8_UNORM,
                    declared: None,
                    hdr_output: false,
                },
            );
            taken.shot = Some(Shot::One { main, image, views });
            taken.depth = fundo.then_some(TakenDepth {
                marked: false,
                texture: depth,
                format: DXGI_FORMAT_R32_FLOAT,
                near: PERTO,
                far: None,
                reversed: true,
                area: [0, 0, FUNDO.0, FUNDO.1],
                hands: Some(Hands {
                    beyond: 0.8,
                    inverse_metres: [2.0, -0.8],
                }),
                camera: None,
                motion: None,
            });
            Picture {
                left: taken,
                right: None,
            }
        }

        /// A sala vista pelo olho direito, com a cabeça sempre no mesmo lugar da sessão: quem anda é a câmera do jogo.
        fn sala(&mut self, sala: &Sala) -> Picture {
            self.sala_de(sala, SALA, SALA)
        }

        /// `fundo`: o tamanho da profundidade. No jogo ela é menor que a imagem, que o DLSS aumenta.
        fn sala_de(&mut self, sala: &Sala, tamanho: (u32, u32), fundo: (u32, u32)) -> Picture {
            let mut picture = self.captura_de(Eye::Right, true, tamanho);
            if let Some(Shot::One { image, .. }) = &mut picture.left.shot {
                image.fov = sala.lente;
            }
            let x = Vec3::new(0.032, 0.0, 0.0);
            let cor = foto_da_sala(sala, x.x, tamanho);
            picture.left.texture =
                textura(&mut self.gpu, tamanho, DXGI_FORMAT_R8G8B8A8_UNORM, &cor);
            let p = cada_raio(sala.lente, fundo, |tx, ty| {
                PERTO / sala.raio(x, Vec3::new(tx, ty, -1.0)).1.max(PERTO)
            });
            let bytes: Vec<u8> = p.iter().flat_map(|p| p.to_le_bytes()).collect();
            let depth = picture.left.depth.as_mut().unwrap();
            depth.texture = textura(&mut self.gpu, fundo, DXGI_FORMAT_R32_FLOAT, &bytes);
            depth.area = [0, 0, fundo.0, fundo.1];
            depth.hands = None;
            depth.camera = Some(sala.cabeca * Pose::new(x, Default::default()));
            picture
        }

        fn ler(&mut self, r: &ID3D12Resource) -> Vec<u8> {
            let (a, b) = (
                D3D12_RESOURCE_STATE_COMMON,
                D3D12_RESOURCE_STATE_RENDER_TARGET,
            );
            self.gpu.enviar(|l| transicao(l, r, a, b)).unwrap();
            let rgba = self.gpu.ler(r, false).unwrap();
            self.gpu.enviar(|l| transicao(l, r, b, a)).unwrap();
            rgba
        }
    }

    /// Refaz o outro olho de uma fita gravada num jogo, na pasta `MB_VR_FITA`, e grava as imagens em `MB_VR_PNG`.
    #[test]
    fn a_fita_de_um_jogo_passa_de_novo() {
        let Some(pasta) = std::env::var_os("MB_VR_FITA").map(std::path::PathBuf::from) else {
            return;
        };
        let indice = std::fs::read_to_string(pasta.join("fita.csv")).unwrap();
        let linhas: Vec<Vec<&str>> = indice.lines().map(|l| l.split(';').collect()).collect();
        let mut mesa = Mesa::nova();
        for cor in linhas.iter().filter(|l| l[0] == "cor") {
            let Some(fundo) = (linhas.iter()).find(|l| l[0] == "profundidade" && l[2] == cor[2])
            else {
                continue;
            };
            let mut imagem = |l: &[&str]| {
                let n = |i: usize| l[i].parse::<u32>().unwrap();
                let size = (n(5), n(6));
                let formato = DXGI_FORMAT(n(7) as i32);
                let nome = format!("{}-{:02}.bin", l[0], n(1));
                let dados = std::fs::read(pasta.join(nome)).unwrap();
                (size, formato, textura(&mut mesa.gpu, size, formato, &dados))
            };
            let (size, formato, textura_cor) = imagem(cor);
            let (area, formato_fundo, textura_fundo) = imagem(fundo);
            let v: Vec<f32> = (cor[8].split(' ').map(|v| v.parse().unwrap())).collect();
            let taken = Taken::de_teste(
                &mesa.gpu.device,
                textura_cor,
                Image {
                    width: size.0,
                    height: size.1,
                    format: formato,
                },
                Source {
                    format: formato,
                    declared: None,
                    hdr_output: false,
                },
            );
            let depth = TakenDepth {
                texture: textura_fundo,
                format: formato_fundo,
                near: v[1],
                far: Some(v[2]).filter(|f| *f > 0.0),
                reversed: v[3] > 0.0,
                area: [0, 0, area.0, area.1],
                hands: None,
                marked: v[15] > 0.0 && std::env::var_os("MB_VR_SEM_MARCA").is_none(),
                camera: None,
                motion: None,
            };
            let olho = View {
                pose: Pose::new(
                    Vec3::new(v[4], v[5], v[6]),
                    mb_vr::math::Quat {
                        x: v[7],
                        y: v[8],
                        z: v[9],
                        w: v[10],
                    },
                ),
                fov: Fov {
                    left: v[11],
                    right: v[12],
                    up: v[13],
                    down: v[14],
                },
            };
            let feita = mesa.stage.draw(&taken, &depth, v[0], olho).unwrap();
            let feita = mesa.ler(&feita);
            gravar(&format!("fita-{:0>2}.png", cor[1]), size, &feita);
        }
    }

    fn gravar(nome: &str, size: (u32, u32), rgba: &[u8]) {
        if let Some(pasta) = std::env::var_os("MB_VR_PNG") {
            let pasta = std::path::PathBuf::from(pasta);
            std::fs::create_dir_all(&pasta).unwrap();
            mb_vr::png::write_rgb(&pasta.join(nome), size.0, size.1, rgba).unwrap();
        }
    }

    #[test]
    fn o_outro_olho_sai_igual_ao_de_verdade() {
        let mut mesa = Mesa::nova();
        for main in Eye::BOTH {
            let picture = mesa.captura(main, true);
            let eyes = mesa.stage.eyes(&picture, None).unwrap();
            let outro = 1 - main.index();
            let lados = [&eyes.left, eyes.right.as_ref().unwrap()];
            assert_eq!(lados[main.index()].as_raw(), picture.left.texture.as_raw());
            let seen = eyes.seen.unwrap();
            for i in 0..2 {
                let certo = olho([-0.032, 0.032][i]);
                assert!(seen[i].pose.position.distance(certo.pose.position) < 1e-5);
                assert!((seen[i].fov.unwrap().left - certo.fov.left).abs() < 1e-5);
            }
            let feita = mesa.ler(lados[outro]);
            let x = [-0.032, 0.032];
            let (certa, original) = (foto(x[outro]), foto(x[main.index()]));
            let nome = ["esquerdo", "direito"][outro];
            gravar(&format!("olho-{nome}-reconstruido.png"), COR, &feita);
            gravar(&format!("olho-{nome}-verdade.png"), COR, &certa);
            // Quanto por cento dos pontos erra mais que 24 de 255.
            let erra = |a: &[u8]| {
                let ruins = a
                    .chunks(4)
                    .zip(certa.chunks(4))
                    .filter(|(a, b)| (0..3).any(|c| a[c].abs_diff(b[c]) > 24))
                    .count();
                100.0 * ruins as f32 / (COR.0 * COR.1) as f32
            };
            let (nossa, sem) = (erra(&feita), erra(&original));
            println!(
                "olho {nome}: {nossa:.2}% errados; a mesma imagem, sem reconstruir: {sem:.2}%"
            );
            assert!(nossa < 3.0 && sem > 5.0 * nossa, "{nossa} {sem}");
        }
        // Mais quadros, para o relógio da GPU ter o que contar.
        let picture = mesa.captura(Eye::Right, true);
        for _ in 0..8 {
            mesa.stage.eyes(&picture, None).unwrap();
        }
        let texto = mesa.stage.report().unwrap();
        println!("{texto}");
        assert!(texto.contains("ms de GPU"));
        assert_eq!(mesa.stage.report(), None);
        mesa.gpu.esperar().unwrap();
        let avisos = mesa.gpu.avisos();
        assert!(avisos.is_empty(), "{avisos:#?}");
    }

    /// Menor: são muitas imagens feitas por raio.
    const SALA: (u32, u32) = (480, 270);

    /// Uma sala com objetos e dois braços diante do rosto, um deles com algo comprido na mão.
    #[derive(Clone, Copy)]
    struct Sala {
        cabeca: Pose,
        /// Quanto a mão esquerda saiu do lugar, nos eixos da cabeça.
        mao: Vec3,
        /// O brilho da imagem toda: o jogo ajusta a exposição aos poucos.
        brilho: f32,
        /// A porta de um carro à esquerda, com a janela em cima: grande, perto e cortada pela borda da imagem.
        porta: bool,
        /// O braço esquerdo sai pelo lado da imagem, e não por baixo.
        corta: bool,
        /// Quem joga, no lugar dos braços diante do rosto: tronco, pernas e um braço de cada lado, a partir da cabeça.
        corpo: bool,
        /// A lente do olho principal.
        lente: Fov,
    }

    impl Sala {
        /// Uma parte translúcida da arma: aparece na cor, e a profundidade não sabe dela.
        fn vidro(&self, de: Vec3, d: Vec3) -> Option<[f32; 3]> {
            let v = Vec3::new;
            capsula(de, d, v(0.15, -0.24, -0.4), v(0.16, -0.17, -0.6), 0.015)
                .map(|_| [0.8, 0.05, 0.05])
        }

        /// Cor e distância até a câmera, ao longo de `d`, que tem `z = -1` nos eixos da cabeça. `de`: nos mesmos eixos.
        fn raio(&self, de: Vec3, d: Vec3) -> ([f32; 3], f32) {
            let v = Vec3::new;
            let braco = [
                (
                    if self.corta {
                        v(-0.3, -0.36, -0.1)
                    } else {
                        v(-0.55, -0.65, -0.2)
                    },
                    v(-0.14, -0.12, -0.45) + self.mao,
                    0.045,
                ),
                (v(0.5, -0.6, -0.2), v(0.2, -0.2, -0.4), 0.045),
                (v(0.2, -0.17, -0.38), v(0.1, -0.12, -0.75), 0.025),
            ];
            // Em pé: a cabeça olha para baixo, e o corpo fica onde está.
            let corpo = [
                (v(-0.21, -0.22, 0.0), v(-0.31, -0.48, -0.04), 0.05),
                (v(-0.31, -0.48, -0.04), v(-0.2, -0.6, -0.33), 0.04),
                (v(0.0, -0.35, 0.02), v(0.0, -0.72, 0.0), 0.15),
                (v(0.21, -0.22, 0.0), v(0.31, -0.48, -0.04), 0.05),
                (v(0.31, -0.48, -0.04), v(0.2, -0.6, -0.33), 0.04),
                (v(-0.09, -0.8, 0.0), v(-0.1, -1.55, -0.02), 0.08),
                (v(0.09, -0.8, 0.0), v(0.1, -1.55, -0.02), 0.08),
            ];
            let volta = self.cabeca.rotation.conjugate();
            let partes: Vec<_> = if self.corpo {
                let [pele, roupa, calca] = [[0.75, 0.5, 0.4], [0.15, 0.15, 0.2], [0.45, 0.3, 0.5]];
                let cores = [pele, pele, roupa, pele, pele, calca, calca];
                (corpo.iter().zip(cores))
                    .map(|(&(a, b, r), cor)| (volta.rotate(a), volta.rotate(b), r, cor))
                    .collect()
            } else {
                let cores = [[0.75, 0.5, 0.4], [0.2, 0.2, 0.25], [0.1, 0.6, 0.6]];
                (braco.iter().zip(cores))
                    .map(|(&(a, b, r), cor)| (a, b, r, cor))
                    .collect()
            };
            let mut perto = f32::MAX;
            let mut cor = [0.0; 3];
            for (a, b, r, tom) in partes {
                if let Some(t) = capsula(de, d, a, b, r).filter(|t| *t < perto) {
                    let p = de + d * t;
                    let faixa = 0.12 * ((p.z + p.x) * 60.0).sin();
                    perto = t;
                    cor = tom.map(|c| c + faixa);
                }
            }
            let (o, d) = (
                self.cabeca.transform_point(de),
                self.cabeca.rotation.rotate(d),
            );
            // Caixas: a sala, por dentro, e três móveis.
            let caixas = [
                (v(-3.0, 0.0, -5.0), v(3.0, 2.8, 4.0)),
                (v(-1.6, 0.0, -2.6), v(-0.7, 1.1, -2.0)),
                (v(0.5, 0.0, -3.6), v(1.2, 1.9, -3.1)),
                (v(-0.3, 0.9, -4.4), v(0.2, 2.1, -4.0)),
                (v(-0.8, 0.0, -1.2), v(-0.7, 1.45, 1.0)),
            ];
            let quantas = 4 + usize::from(self.porta);
            for (n, (min, max)) in caixas.into_iter().take(quantas).enumerate() {
                let (mut entra, mut sai) = (0.0f32, f32::MAX);
                for (o, d, a, b) in [
                    (o.x, d.x, min.x, max.x),
                    (o.y, d.y, min.y, max.y),
                    (o.z, d.z, min.z, max.z),
                ] {
                    let (a, b) = ((a - o) / d, (b - o) / d);
                    entra = entra.max(a.min(b));
                    sai = sai.min(a.max(b));
                }
                let t = if n == 0 { sai } else { entra };
                if t > 0.0 && (n == 0 || entra < sai) && t < perto {
                    let p = o + d * t;
                    let q = [p.x + 0.37 * p.y, p.y + 0.21 * p.z, p.z + 0.13 * p.x];
                    let onda =
                        |i: usize, f: f32| (q[i] * f).sin() * (q[(i + 1) % 3] * f * 0.7).cos();
                    // Desenho grande, médio e fino, como tijolo, cartaz e sujeira.
                    let luz =
                        0.45 + 0.2 * onda(0, 2.0) + 0.12 * onda(1, 9.0) + 0.08 * onda(2, 31.0);
                    let tom = [
                        [0.9, 0.85, 0.8],
                        [0.5, 0.9, 0.6],
                        [0.9, 0.5, 0.4],
                        [0.5, 0.6, 1.0],
                        [0.1, 0.25, 0.2],
                    ][n];
                    perto = t;
                    cor = tom.map(|c: f32| (c * (luz + 0.1 * onda(1, 3.0))).clamp(0.0, 1.0));
                }
            }
            (cor, perto)
        }
    }

    fn capsula(o: Vec3, d: Vec3, a: Vec3, b: Vec3, r: f32) -> Option<f32> {
        // Aproximação por passos: a distância até o eixo diz quanto dá para andar.
        let (eixo, len) = (b - a, d.length());
        let mut t = 0.0;
        for _ in 0..48 {
            let p = o + d * t;
            let h = ((p - a).dot(eixo) / eixo.dot(eixo)).clamp(0.0, 1.0);
            let falta = p.distance(a + eixo * h) - r;
            if falta < 5e-4 {
                return Some(t);
            }
            t += falta / len;
            if t > 1.9 {
                return None;
            }
        }
        Some(t)
    }

    /// Em várias threads: são muitos raios.
    fn cada_raio<T: Send>(l: Fov, size: (u32, u32), f: impl Fn(f32, f32) -> T + Sync) -> Vec<T> {
        const PARTES: u32 = 4;
        let entre = |a: f32, b: f32, t: f32| a.tan() + (b.tan() - a.tan()) * t;
        let linhas = |de: u32, ate: u32| -> Vec<T> {
            (de * size.0..ate * size.0)
                .map(|i| {
                    let (x, y) = ((i % size.0) as f32 + 0.5, (i / size.0) as f32 + 0.5);
                    f(
                        entre(l.left, l.right, x / size.0 as f32),
                        entre(l.up, l.down, y / size.1 as f32),
                    )
                })
                .collect()
        };
        std::thread::scope(|s| {
            let partes: Vec<_> = (0..PARTES)
                .map(|n| {
                    let linhas = &linhas;
                    s.spawn(move || linhas(n * size.1 / PARTES, (n + 1) * size.1 / PARTES))
                })
                .collect();
            partes.into_iter().flat_map(|p| p.join().unwrap()).collect()
        })
    }

    fn foto_da_sala(sala: &Sala, x: f32, tamanho: (u32, u32)) -> Vec<u8> {
        let l = sala.lente;
        let passo = (l.right.tan() - l.left.tan()) / tamanho.0 as f32 / 4.0;
        cada_raio(l, tamanho, |tx, ty| {
            let mut soma = [0.0; 3];
            for (dx, dy) in [(-1.0, -1.0), (1.0, 1.0)] {
                let d = Vec3::new(tx + dx * passo, ty + dy * passo, -1.0);
                let de = Vec3::new(x, 0.0, 0.0);
                let vidro = sala.vidro(de, d).filter(|_| !sala.corpo);
                let c = vidro.unwrap_or_else(|| sala.raio(de, d).0);
                soma.iter_mut().zip(c).for_each(|(s, c)| *s += c / 2.0);
            }
            let [r, g, b] = soma.map(|c| c * sala.brilho);
            [r, g, b, 1.0].map(|c| (c * 255.0).round() as u8)
        })
        .concat()
    }

    /// Os pontos que o olho em `x` vê e o outro não.
    fn descobertos(sala: &Sala, x: f32, tamanho: (u32, u32)) -> Vec<bool> {
        let l = sala.lente;
        cada_raio(l, tamanho, |tx, ty| {
            let (_, z) = sala.raio(Vec3::new(x, 0.0, 0.0), Vec3::new(tx, ty, -1.0));
            let la = tx + 2.0 * x / z;
            la < l.left.tan()
                || la > l.right.tan()
                || sala
                    .raio(Vec3::new(-x, 0.0, 0.0), Vec3::new(la, ty, -1.0))
                    .1
                    < z * 0.97
        })
    }

    /// A lente do jogo, com o olho direito como principal.
    fn aberta() -> Fov {
        lens_for([olho(-0.032), olho(0.032)], Eye::Right, 0.052)
    }

    /// O que o olho esquerdo mostra no headset. A imagem vai além.
    fn no_headset(l: Fov, tamanho: (u32, u32)) -> Vec<bool> {
        let ve = mb_vr::fake::quest3_fov(true);
        cada_raio(l, tamanho, |tx, _| {
            (ve.left.tan()..ve.right.tan()).contains(&tx)
        })
    }

    /// Erro médio e parte de pontos bem errados (24 de 255), só onde `vale`.
    fn erro(feita: &[u8], certa: &[u8], vale: &[bool]) -> (f32, f32) {
        let (mut soma, mut ruins, mut n) = (0.0, 0.0, 0.0f32);
        for ((a, b), _) in (feita.chunks(4).zip(certa.chunks(4)).zip(vale)).filter(|(_, v)| **v) {
            let d = [0, 1, 2].map(|c| f32::from(a[c].abs_diff(b[c])));
            soma += d.iter().sum::<f32>() / 3.0;
            ruins += f32::from(d.iter().any(|d| *d > 24.0));
            n += 1.0;
        }
        (soma / n.max(1.0), 100.0 * ruins / n.max(1.0))
    }

    /// Andando e com a mão mexendo rápido, o que aparece atrás dela é o que já se viu ali, e não a própria mão.
    #[test]
    fn atras_da_mao_aparece_o_fundo_ja_visto() {
        andar(1.0, 0.5);
    }

    /// O guardado antes de o jogo mudar a exposição aparece com o brilho de agora.
    #[test]
    fn o_fundo_guardado_acompanha_o_brilho() {
        andar(0.7, 0.7);
    }

    fn andar(ultimo_brilho: f32, limite: f32) {
        let salas: Vec<_> = (0..15)
            .map(|n| {
                let t = n as f32 / 60.0;
                let giro = mb_vr::math::Quat::from_yaw(0.5 * (t * 5.0).sin());
                Sala {
                    cabeca: Pose::new(Vec3::new(0.3 * t, 1.6, -1.4 * t), giro),
                    mao: Vec3::new(0.15 * (t * 12.0).sin(), 0.08 * (t * 9.0).sin(), 0.0),
                    brilho: if n < 14 { 1.0 } else { ultimo_brilho },
                    porta: false,
                    corpo: false,
                    corta: false,
                    lente: lente(),
                }
            })
            .collect();
        let ultima = salas.last().unwrap();
        let certa = foto_da_sala(ultima, -0.032, SALA);
        let furos = descobertos(ultima, -0.032, SALA);
        let resto: Vec<_> = furos.iter().map(|f| !f).collect();
        gravar("mao-certa.png", SALA, &certa);
        let mut mesa = Mesa::nova();
        let fotos: Vec<_> = salas.iter().map(|s| mesa.sala(s)).collect();
        let [sem, com] = [false, true].map(|lembra| {
            let mut feita = Vec::new();
            for foto in &fotos {
                if !lembra {
                    mesa.stage.plate = None;
                }
                let eyes = mesa.stage.eyes(foto, None).unwrap();
                feita = mesa.ler(&eyes.left);
            }
            gravar(&format!("mao-{lembra}.png"), SALA, &feita);
            let (atras, outros) = (erro(&feita, &certa, &furos), erro(&feita, &certa, &resto));
            println!("lembra {lembra}: atrás da mão {atras:.1?}, no resto {outros:.2?}");
            assert!(outros.1 < 3.0, "{outros:?}");
            atras.1
        });
        assert!(com < limite * sem && com < 18.0, "{com} {sem}");
        let avisos = mesa.gpu.avisos();
        assert!(avisos.is_empty(), "{avisos:#?}");
    }

    /// Olhando para o próprio corpo: ao lado dos braços aparece o chão, sem riscos. `anda`: a cabeça abaixou aos poucos, ou o
    /// jogo já começou assim e ninguém viu nada antes.
    #[test]
    fn ao_lado_do_corpo_aparece_o_chao() {
        const COR: (u32, u32) = (688, 387);
        const FUNDO: (u32, u32) = (458, 258);
        let mut mesa = Mesa::nova();
        for anda in [false, true] {
            let salas: Vec<_> = (0..6)
                .map(|n| {
                    let falta = if anda { 1.0 - n as f32 / 5.0 } else { 0.0 };
                    let baixo = mb_vr::math::Quat::from_axis_angle(
                        Vec3::RIGHT,
                        (-70.0 + 45.0 * falta).to_radians(),
                    );
                    Sala {
                        cabeca: Pose::new(Vec3::new(0.0, 1.7, -0.3), baixo),
                        mao: Vec3::default(),
                        brilho: 1.0,
                        porta: false,
                        corpo: true,
                        corta: false,
                        lente: aberta(),
                    }
                })
                .collect();
            let ultima = salas.last().unwrap();
            mesa.stage.plate = None;
            let mut feita = Vec::new();
            for sala in &salas {
                let foto = mesa.sala_de(sala, COR, FUNDO);
                let eyes = mesa.stage.eyes(&foto, None).unwrap();
                feita = mesa.ler(&eyes.left);
            }
            let certa = foto_da_sala(ultima, -0.032, COR);
            let furos = descobertos(ultima, -0.032, COR);
            let ve = no_headset(ultima.lente, COR);
            let resto: Vec<_> = furos.iter().zip(&ve).map(|(f, v)| !f && *v).collect();
            let furos: Vec<_> = furos.iter().zip(&ve).map(|(f, v)| *f && *v).collect();
            gravar("corpo-certa.png", COR, &certa);
            gravar(&format!("corpo-{anda}.png"), COR, &feita);
            let (atras, outros) = (erro(&feita, &certa, &furos), erro(&feita, &certa, &resto));
            // Onde a borda da imagem corta o braço: ele não pode ir até o canto.
            let canto: Vec<_> = (furos.iter().enumerate())
                .map(|(i, f)| *f && (i as u32 % COR.0) < COR.0 / 4)
                .collect();
            let canto = erro(&feita, &certa, &canto);
            println!(
                "corpo, andou {anda}: {atras:.1?}, no canto {canto:.1?}, no resto {outros:.2?}"
            );
            assert!(canto.1 < 60.0 && atras.0 < 22.0 && outros.1 < 1.5);
        }
        let avisos = mesa.gpu.avisos();
        assert!(avisos.is_empty(), "{avisos:#?}");
    }

    /// O braço esticado para a frente e a porta de um carro, no lado de fora do outro olho: com a lente aberta para lá não há o
    /// que adivinhar.
    #[test]
    fn o_que_esta_perto_no_canto_sai_da_imagem() {
        const COR: (u32, u32) = (1032, 580);
        const FUNDO: (u32, u32) = (688, 387);
        let mut mesa = Mesa::nova();
        for (nome, porta) in [("braco", false), ("porta", true)] {
            for (qual, lente) in [("fechada", lente()), ("aberta", aberta())] {
                let sala = Sala {
                    cabeca: Pose::new(Vec3::new(0.0, 1.6, 0.0), Default::default()),
                    mao: Vec3::new(-0.05, 0.05, 0.0),
                    brilho: 1.0,
                    porta,
                    corpo: false,
                    corta: true,
                    lente,
                };
                mesa.stage.plate = None;
                let foto = mesa.sala_de(&sala, COR, FUNDO);
                let eyes = mesa.stage.eyes(&foto, None).unwrap();
                let feita = mesa.ler(&eyes.left);
                let certa = foto_da_sala(&sala, -0.032, COR);
                gravar(&format!("canto-{nome}-certa-{qual}.png"), COR, &certa);
                gravar(&format!("canto-{nome}-{qual}.png"), COR, &feita);
                // Nos 20 graus de fora do que o headset mostra: o que está perto, e onde a pele aparece sem ser.
                let olho = Vec3::new(-0.032, 0.0, 0.0);
                let perto = cada_raio(lente, COR, |tx, ty| {
                    (-54f32..-34.0)
                        .contains(&tx.atan().to_degrees())
                        .then(|| sala.raio(olho, Vec3::new(tx, ty, -1.0)).1 < 0.8)
                });
                let canto: Vec<_> = (perto.iter().zip(feita.chunks(4)))
                    .map(|(p, c)| p.is_some_and(|p| p || c[0] > c[1].saturating_add(45)))
                    .collect();
                let e = erro(&feita, &certa, &canto);
                println!("canto, {nome}, lente {qual}: {e:.1?}");
                assert!(e.1 > 15.0 || qual == "aberta", "{e:?}");
                assert!(e.1 < 6.0 || qual == "fechada", "{e:?}");
            }
        }
    }

    #[test]
    fn a_lente_abre_para_o_lado_do_outro_olho() {
        let views = [olho(-0.032), olho(0.032)];
        let direito = lens_for(views, Eye::Right, 0.052);
        let esquerdo = lens_for(views, Eye::Left, 0.052);
        assert!((direito.left + esquerdo.right).abs() < 1e-6);
        assert!((direito.right + esquerdo.left).abs() < 1e-6);
        assert!((63.0..64.5).contains(&-direito.left.to_degrees()));
        assert!((56.0..58.0).contains(&direito.right.to_degrees()));
        // Um braço a 10 cm à frente, no fim da vista do outro olho, está na imagem.
        let braco = views[0].fov.left.tan() * 0.1 - 0.064;
        assert!((braco / 0.1).atan() >= direito.left - 1e-6);
    }

    /// O que sai do quadro do olho principal ainda está perto: a porta continua até a borda, sem a cor da janela.
    #[test]
    fn a_porta_do_carro_continua_ate_a_borda() {
        let sala = Sala {
            cabeca: Pose::new(Vec3::new(0.0, 1.6, 0.0), Default::default()),
            mao: Vec3::new(0.0, -1.0, 0.0),
            brilho: 1.0,
            porta: true,
            corpo: false,
            corta: false,
            lente: aberta(),
        };
        let certa = foto_da_sala(&sala, -0.032, SALA);
        let mut mesa = Mesa::nova();
        let foto = mesa.sala(&sala);
        let eyes = mesa.stage.eyes(&foto, None).unwrap();
        let feita = mesa.ler(&eyes.left);
        gravar("porta-certa.png", SALA, &certa);
        gravar("porta-feita.png", SALA, &feita);
        let perto = cada_raio(sala.lente, SALA, |tx, ty| {
            let de = Vec3::new(-0.032, 0.0, 0.0);
            (-54f32.to_radians().tan()..0.0).contains(&tx)
                && sala.raio(de, Vec3::new(tx, ty, -1.0)).1 < 0.8
        });
        let porta = perto;
        assert!(porta.iter().filter(|p| **p).count() > 500);
        let e = erro(&feita, &certa, &porta);
        println!("porta: {e:.1?}");
        assert!(e.0 < 6.0 && e.1 < 2.0, "{e:?}");
    }

    #[test]
    fn sem_profundidade_a_mesma_imagem_nos_dois() {
        let mut mesa = Mesa::nova();
        let picture = mesa.captura(Eye::Left, false);
        let eyes = mesa.stage.eyes(&picture, None).unwrap();
        assert!(eyes.right.is_none());
        let seen = eyes.seen.unwrap();
        assert_eq!(seen[0], seen[1]);
        assert!(mesa.stage.report().unwrap().contains("sem profundidade"));
    }

    /// Quem some enquanto a placa ainda usa.
    struct Vigia {
        fila: ID3D12Fence,
        enviados: AtomicU64,
        cedo: AtomicU64,
        sumiram: AtomicU64,
        /// Até que ponto da fila cada objeto está em uso.
        usos: Mutex<HashMap<usize, u64>>,
    }

    impl Vigia {
        fn novo(gpu: &Gpu) -> &'static Self {
            // SAFETY: device vivo.
            let fila = unsafe { gpu.device.CreateFence(0, D3D12_FENCE_FLAG_NONE) }.unwrap();
            // Os avisos podem chegar depois do teste.
            Box::leak(Box::new(Self {
                fila,
                enviados: 0.into(),
                cedo: 0.into(),
                sumiram: 0.into(),
                usos: Mutex::default(),
            }))
        }

        /// O último trabalho enviado usa este objeto.
        fn usa(&'static self, objeto: &impl Interface) {
            unsafe extern "system" fn sumiu(dados: *mut core::ffi::c_void) {
                // SAFETY: é o par de `usa`, entregue uma vez só.
                let par = unsafe { Box::from_raw(dados.cast::<(&'static Vigia, usize)>()) };
                let (v, chave) = *par;
                v.sumiram.fetch_add(1, SeqCst);
                let ate = v.usos.lock().unwrap().remove(&chave).unwrap_or(0);
                // A nossa cerca vem logo depois da de quem solta: um instante de folga, bem menor que o atraso da porta.
                if !gpu::wait(&v.fila, ate, 20) {
                    v.cedo.fetch_add(1, SeqCst);
                }
            }
            let chave = objeto.as_raw() as usize;
            let ate = self.enviados.load(SeqCst);
            if self.usos.lock().unwrap().insert(chave, ate).is_none() {
                let avisa: ID3DDestructionNotifier = objeto.cast().unwrap();
                let dados = Box::into_raw(Box::new((self, chave)));
                // SAFETY: a função vale para sempre, e os dados até ela ser chamada.
                unsafe { avisa.RegisterDestructionCallback(Some(sumiu), dados.cast()) }.unwrap();
            }
        }

        /// O que `stage` acabou de enviar, com a imagem que ele leu.
        fn enviado(&'static self, gpu: &Gpu, stage: &Rebuild, picture: &Picture) {
            let n = self.enviados.fetch_add(1, SeqCst) + 1;
            // SAFETY: fila e fence vivas.
            unsafe { gpu.queue.Signal(&self.fila, n) }.unwrap();
            let (work, plate) = (stage.work.as_ref().unwrap(), stage.plate.as_ref().unwrap());
            work.maps.iter().for_each(|m| self.usa(m));
            self.usa(&work.out);
            self.usa(&work.pipeline);
            plate.kept.iter().flatten().for_each(|t| self.usa(t));
            self.usa(&plate.blurred);
            self.usa(&plate.pipeline);
            self.usa(&picture.left.texture);
            self.usa(&picture.left.depth.as_ref().unwrap().texture);
            let quadro = &stage.frames[(stage.sent - 1) as usize % IN_FLIGHT];
            self.usa(&quadro.allocator);
            self.usa(&quadro.list);
            self.usa(&stage.views);
            self.usa(&stage.fence);
        }
    }

    /// Prende a fila: nada enviado depois disto começa antes de `abrir`.
    fn prender(gpu: &Gpu) -> ID3D12Fence {
        // SAFETY: device e fila vivos.
        unsafe {
            let porta: ID3D12Fence = gpu.device.CreateFence(0, D3D12_FENCE_FLAG_NONE).unwrap();
            gpu.queue.Wait(&porta, 1).unwrap();
            porta
        }
    }

    fn abrir_em(porta: ID3D12Fence, ms: u64) -> std::thread::JoinHandle<()> {
        std::thread::spawn(move || {
            std::thread::sleep(Duration::from_millis(ms));
            // SAFETY: fence viva.
            unsafe { porta.Signal(1) }.unwrap();
        })
    }

    /// Troca de lente, de olho principal, de tamanho e de profundidade (a dos quadros gerados é do tamanho da imagem), sempre
    /// com a placa atrasada, e o fim no meio de tudo.
    #[test]
    fn nada_some_com_a_placa_ainda_usando() {
        let mut mesa = Mesa::nova();
        let vigia = Vigia::novo(&mesa.gpu);
        let (cheia, meia) = (SALA, (SALA.0 / 2, SALA.1 / 2));
        let passos = [
            (Eye::Right, cheia, meia, lente()),
            (Eye::Right, cheia, meia, aberta()),
            (Eye::Right, cheia, cheia, aberta()),
            (Eye::Right, cheia, meia, aberta()),
            (Eye::Left, cheia, meia, aberta()),
            (Eye::Left, meia, meia, aberta()),
            (Eye::Right, cheia, cheia, lente()),
        ];
        // Prontas antes: fazer uma textura espera a placa, e aí ela nunca estaria atrasada.
        let imagens = passos.map(|(main, tamanho, fundo, lente)| {
            let mut picture = mesa.captura_de(main, true, tamanho);
            if let Some(Shot::One { image, .. }) = &mut picture.left.shot {
                image.fov = lente;
            }
            let cinza = |(w, h): (u32, u32), v: [u8; 4]| v.repeat((w * h) as usize);
            let (cor, perto) = (cinza(tamanho, [90; 4]), cinza(fundo, 0.01f32.to_le_bytes()));
            picture.left.texture =
                textura(&mut mesa.gpu, tamanho, DXGI_FORMAT_R8G8B8A8_UNORM, &cor);
            let depth = picture.left.depth.as_mut().unwrap();
            depth.texture = textura(&mut mesa.gpu, fundo, DXGI_FORMAT_R32_FLOAT, &perto);
            depth.area = [0, 0, fundo.0, fundo.1];
            picture
        });
        let mut portas = Vec::new();
        for picture in imagens {
            portas.push(abrir_em(prender(&mesa.gpu), 150));
            let eyes = mesa.stage.eyes(&picture, None).unwrap();
            vigia.enviado(&mesa.gpu, &mesa.stage, &picture);
            // Quem chamou já não segura nada.
            drop((eyes, picture));
        }
        let Mesa { gpu, stage, .. } = mesa;
        drop(stage);
        portas.into_iter().for_each(|p| p.join().unwrap());
        gpu.esperar().unwrap();
        let sumiram = vigia.sumiram.load(SeqCst);
        println!("{sumiram} objetos soltos");
        assert!(sumiram > 40, "{sumiram}");
        assert_eq!(vigia.cedo.load(SeqCst), 0);
        assert_eq!(gpu.avisos(), [""; 0]);
    }

    /// A placa pode atrasar mais do que o fim espera: aí é melhor vazar a memória que soltar.
    #[test]
    fn com_a_placa_parada_o_fim_nao_solta_nada() {
        let mut mesa = Mesa::nova();
        let vigia = Vigia::novo(&mesa.gpu);
        let picture = mesa.captura(Eye::Right, true);
        let porta = prender(&mesa.gpu);
        mesa.stage.eyes(&picture, None).unwrap();
        vigia.enviado(&mesa.gpu, &mesa.stage, &picture);
        drop(picture);
        let porta = abrir_em(porta, u64::from(3 * WAIT_MS));
        let Mesa { gpu, stage, .. } = mesa;
        drop(stage);
        let cedo = vigia.cedo.load(SeqCst);
        porta.join().unwrap();
        gpu.esperar().unwrap();
        assert_eq!(cedo, 0, "soltos com a placa ainda usando");
    }

    /// Valores que não deviam existir, e uma mão que corre pela borda: a conta termina, e a imagem seguinte sai certa.
    #[test]
    fn profundidade_estragada_nao_trava_nem_fica() {
        let mut mesa = Mesa::nova();
        let tempo = |mesa: &mut Mesa, p: &Picture| {
            let eyes = mesa.stage.eyes(p, None).unwrap();
            let agora = Instant::now();
            let feita = mesa.ler(eyes.right.as_ref().map(|_| &eyes.left).unwrap());
            (feita, agora.elapsed())
        };
        let mut boa = mesa.captura(Eye::Right, true);
        if let Some(Shot::One { image, .. }) = &mut boa.left.shot {
            // A mesma lente: assim o fundo guardado também é usado.
            image.fov = aberta();
        }
        let (certa, normal) = tempo(&mut mesa, &boa);
        let ruins = [
            f32::NAN,
            f32::INFINITY,
            -f32::INFINITY,
            0.0,
            1.0,
            -1.0,
            1e30,
            f32::MIN_POSITIVE,
        ];
        let mut pior = Duration::ZERO;
        for quadro in 0..12u32 {
            let mut p = mesa.captura(Eye::Right, true);
            if let Some(Shot::One { image, .. }) = &mut p.left.shot {
                image.fov = aberta();
            }
            let mao = (quadro * 211) % FUNDO.0;
            let bytes: Vec<u8> = (0..FUNDO.0 * FUNDO.1)
                .flat_map(|n| {
                    let (x, y) = (n % FUNDO.0, n / FUNDO.0);
                    let v = if x.abs_diff(mao) < 60 {
                        0.95
                    } else if quadro < 8 {
                        ruins[quadro as usize]
                    } else {
                        ruins[((x / 3 + y / 5 + quadro) % 8) as usize]
                    };
                    v.to_le_bytes()
                })
                .collect();
            p.left.depth.as_mut().unwrap().texture =
                textura(&mut mesa.gpu, FUNDO, DXGI_FORMAT_R32_FLOAT, &bytes);
            let levou = tempo(&mut mesa, &p).1;
            println!("quadro {quadro}: {levou:?}");
            pior = pior.max(levou);
        }
        let (depois, _) = tempo(&mut mesa, &boa);
        let ruim = certa
            .iter()
            .zip(&depois)
            .filter(|(a, b)| a.abs_diff(**b) > 24)
            .count();
        let ruim = 100.0 * ruim as f32 / certa.len() as f32;
        println!("normal {normal:?}, pior estragada {pior:?}; depois, {ruim:.2}% diferente");
        // Um laço sem fim não chegaria aqui. O pior caso é o de BUSCA inteira em todos os pontos, na placa por software.
        assert!(pior < Duration::from_secs(20), "{pior:?}");
        assert!(ruim < 2.0, "{ruim}");
        // SAFETY: device vivo.
        unsafe { mesa.gpu.device.GetDeviceRemovedReason() }.unwrap();
        assert_eq!(mesa.gpu.avisos(), [""; 0]);
    }

    #[test]
    fn corte_e_o_pedaco_que_o_olho_ve() {
        let (fov, part) = cut(lente(), mb_vr::fake::quest3_fov(true));
        let Part::Window([l, t, r, b]) = part else {
            panic!("{part:?}");
        };
        assert!(l.abs() < 1e-5 && t.abs() < 1e-5 && (b - 1.0).abs() < 1e-5);
        let dentro = (40f32.to_radians().tan() + 54f32.to_radians().tan())
            / (2.0 * 54f32.to_radians().tan());
        assert!((r - dentro).abs() < 1e-5);
        assert!((fov.right - 40f32.to_radians()).abs() < 1e-6);
        // Lente menor que a visão: aparece só o que existe.
        let pequena = Fov {
            left: -0.3,
            right: 0.3,
            up: 0.2,
            down: -0.2,
        };
        let (fov, part) = cut(pequena, lente());
        assert_eq!((fov, part.window()), (pequena, [0.0, 0.0, 1.0, 1.0]));
    }
}
